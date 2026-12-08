using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SocklessMail.Api.Mailbox;
using SocklessMail.Api.Search;

namespace SocklessMail.Tests;

public sealed class SemanticSearchTests : IDisposable
{
    private static readonly Guid Account = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"sockless-semantic-{Guid.NewGuid():N}.db");
    private readonly SearchIndexStore _store;

    private CancellationToken Ct => TestContext.Current.CancellationToken;

    public SemanticSearchTests() => _store = new SearchIndexStore(_path);

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var file in new[] { _path, _path + "-wal", _path + "-shm" }.Where(File.Exists))
        {
            File.Delete(file);
        }
    }

    /// <summary>Vectors over three "concepts": travel, money, food.</summary>
    private static float[] V(float travel, float money, float food) => VectorMath.Normalize([travel, money, food]);

    private static IndexedMessage Message(uint uid, string subject, string body, string from = "Bob <bob@example.test>", int daysAgo = 1, string folder = "INBOX") =>
        new("alice", Account, folder, 1, uid, DateTimeOffset.UtcNow.AddDays(-daysAgo), true, false, false, false, 10, false, subject,
            [new AddressDto(from.Split('<')[0].Trim(), from.Split('<', '>')[1])], [], null, null, body);

    private async Task SeedAsync()
    {
        await _store.FolderAsync(Account, "INBOX", 1, Ct);
        await _store.FolderAsync(Account, "Other", 1, Ct);
        await _store.AddAsync([
            Message(1, "Oslo", "Departure Friday 08:15, seat 14C.", daysAgo: 5),
            Message(2, "Invoice 113", "Consulting, due in 30 days.", "Carol <carol@example.test>", daysAgo: 4),
            Message(3, "Lunch", "Moved to Thursday.", daysAgo: 3),
            Message(4, "Trip notes", "Pack the travel adapter.", daysAgo: 2),
            Message(5, "Rome", "Your boarding pass.", daysAgo: 1, folder: "Other"),
        ], Ct);
        await _store.ResetVectorsAsync("test", Ct);
        var pending = await _store.PendingEmbeddingAsync([Account], 100, Ct);
        Assert.Equal(5, pending.Count);
        var vectors = new Dictionary<string, float[]>
        {
            ["Oslo"] = V(1, 0, 0.05f),
            ["Invoice 113"] = V(0, 1, 0),
            ["Lunch"] = V(0, 0.1f, 1),
            ["Trip notes"] = V(0.9f, 0, 0.2f),
            ["Rome"] = V(1, 0.05f, 0),
        };
        await _store.SaveVectorsAsync(pending.Select(p => (p.Id, (IReadOnlyList<byte[]>)[VectorMath.Quantize(vectors[p.Subject])])).ToList(), Ct);
    }

    private static readonly Dictionary<Guid, IReadOnlyCollection<string>> Inbox = new() { [Account] = ["INBOX"] };

    private async Task<string[]> Search(string query, float[]? meaning, bool byRelevance = true, Dictionary<Guid, IReadOnlyCollection<string>>? semanticFolders = null)
    {
        var (hits, _) = await _store.SearchAsync("alice", SearchTerms.Parse(query, allowEmpty: true), Inbox, 50, Ct, byRelevance, meaning, semanticFolders ?? Inbox, 0.5f);
        return hits.Select(h => h.Message.Subject).ToArray();
    }

    [Fact]
    public async Task Messages_close_in_meaning_are_found_without_the_words()
    {
        await SeedAsync();
        Assert.Empty(await _store.PendingEmbeddingAsync([Account], 10, Ct));

        // "flight" is in no message; the travel ones are close to it. Rome is in a folder not searched.
        Assert.Equal(["Oslo", "Trip notes"], await Search("flight", V(1, 0, 0)));
        // Words and meaning together: the message with both comes first.
        Assert.Equal(["Trip notes", "Oslo"], await Search("adapter", V(1, 0, 0)));
        // Newest first instead of best first.
        Assert.Equal(["Trip notes", "Oslo"], await Search("flight", V(1, 0, 0), byRelevance: false));
        // Fields and dates still apply to what the meaning finds.
        Assert.Empty(await Search("flight from:carol", V(1, 0, 0)));
        Assert.Equal(["Invoice 113"], await Search("money from:carol", V(0, 1, 0)));
        Assert.Equal(["Trip notes"], await Search($"flight after:{DateTime.UtcNow.AddDays(-3):yyyy-MM-dd}", V(1, 0, 0)));
        Assert.Equal(["Oslo"], await Search("flight -adapter", V(1, 0, 0)));
        // Without vectors for the folder, only the words count.
        Assert.Empty(await Search("flight", V(1, 0, 0), semanticFolders: []));
        Assert.Empty(await Search("flight", null));
    }

    [Fact]
    public async Task Vectors_go_with_their_messages_and_another_embedder()
    {
        await SeedAsync();
        Assert.Equal((5, 5), await _store.EmbeddedCountAsync(Account, Ct));
        await _store.DeleteUidsAsync(Account, "INBOX", [1], Ct);
        Assert.Equal((4, 4), await _store.EmbeddedCountAsync(Account, Ct));
        Assert.Equal(["Trip notes"], await Search("flight", V(1, 0, 0)));

        await _store.DeleteVectorsAsync(Account, Ct);
        Assert.Equal((0, 4), await _store.EmbeddedCountAsync(Account, Ct));
        Assert.Empty(await _store.EmbeddedAccountsAsync(Ct));

        await _store.ResetVectorsAsync("other", Ct);
        Assert.Equal("other", await _store.VectorIdentityAsync(Ct));
        Assert.Equal(4, (await _store.PendingEmbeddingAsync([Account], 10, Ct)).Count);
    }

    [Fact]
    public void Stored_vectors_keep_their_direction()
    {
        var a = VectorMath.Normalize(Enumerable.Range(0, 384).Select(i => MathF.Sin(i)).ToArray());
        var b = VectorMath.Normalize(Enumerable.Range(0, 384).Select(i => MathF.Cos(i * 0.7f)).ToArray());
        var exact = a.Zip(b, (x, y) => x * y).Sum();
        Assert.Equal(exact, VectorMath.Similarity(a, VectorMath.Quantize(b)), 0.01f);
        Assert.Equal(1f, VectorMath.Similarity(a, VectorMath.Quantize(a)), 0.01f);
        Assert.True(float.IsNaN(VectorMath.Similarity(a, VectorMath.Quantize(b[..10]))));
    }

    [Fact]
    public void Long_text_is_cut_into_a_few_chunks_at_sentence_ends()
    {
        Assert.Empty(EmbeddingIndexer.Chunks("", "  "));
        Assert.Equal(["Hello\n\nShort text."], EmbeddingIndexer.Chunks("Hello", "Short text."));

        var sentence = "This sentence is about forty-five characters. ";
        var chunks = EmbeddingIndexer.Chunks("Subject", string.Concat(Enumerable.Repeat(sentence, 200)));
        Assert.Equal(EmbeddingIndexer.MaxChunks, chunks.Count);
        Assert.All(chunks, c => Assert.InRange(c.Length, 600, EmbeddingIndexer.ChunkLength));
        Assert.All(chunks, c => Assert.EndsWith(".", c));
        Assert.StartsWith("Subject", chunks[0]);

        var paragraphs = string.Join("\n\n", Enumerable.Range(1, 5).Select(i => new string((char)('a' + i), 500)));
        Assert.Equal(3, EmbeddingIndexer.Chunks("S", paragraphs).Count);
    }

    [Fact]
    public async Task An_endpoint_is_asked_in_batches_with_prefixes_and_its_key()
    {
        var handler = new FakeEndpoint();
        var embedder = new EndpointEmbedder(new HttpClient(handler), "http://embed.test/v1/", "nomic", "secret", "search_query: ", "search_document: ");
        var vectors = await embedder.EmbedAsync(Enumerable.Range(0, 40).Select(i => $"text {i}").ToList(), query: false, Ct);
        Assert.Equal(40, vectors.Length);
        Assert.All(vectors, v => Assert.Equal(1f, MathF.Sqrt(v.Sum(x => x * x)), 0.001f));
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal("http://embed.test/v1/embeddings", handler.Requests[0].Url);
        Assert.Equal("Bearer secret", handler.Requests[0].Authorization);
        Assert.Equal("search_document: text 0", handler.Requests[0].Body["input"]![0]!.GetValue<string>());
        Assert.Equal("nomic", handler.Requests[0].Body["model"]!.GetValue<string>());

        await embedder.EmbedAsync(["q"], query: true, Ct);
        Assert.Equal("search_query: q", handler.Requests[^1].Body["input"]![0]!.GetValue<string>());
        Assert.StartsWith("endpoint:http://embed.test/v1/|nomic|", embedder.Identity);

        handler.Status = HttpStatusCode.Unauthorized;
        var error = await Assert.ThrowsAsync<EmbeddingUnavailableException>(() => embedder.EmbedAsync(["x"], query: true, Ct));
        Assert.Contains("401", error.Message);
    }

    [Fact]
    public async Task The_built_in_model_ranks_by_meaning_across_languages()
    {
        // The model files are downloaded by the app; point SOCKLESS_TEST_MODEL_DIR at a copy to run this.
        var dir = Environment.GetEnvironmentVariable("SOCKLESS_TEST_MODEL_DIR");
        if (string.IsNullOrEmpty(dir) || !File.Exists(Path.Combine(dir, "model_quantized.onnx")))
        {
            Assert.Skip("SOCKLESS_TEST_MODEL_DIR is not set");
        }

        var storage = Path.Combine(Path.GetTempPath(), $"sockless-model-{Guid.NewGuid():N}");
        var options = new SocklessMail.Api.SocklessMailOptions { StorageDirectory = storage };
        var model = new BuiltInModel(options, null!, Microsoft.Extensions.Logging.Abstractions.NullLogger<BuiltInModel>.Instance);
        Directory.CreateDirectory(model.Directory);
        File.Copy(Path.Combine(dir, "model_quantized.onnx"), model.ModelPath);
        File.Copy(Path.Combine(dir, "sentencepiece.bpe.model"), model.TokenizerPath);
        try
        {
            using var embedder = new BuiltInEmbedder(model);
            var query = (await embedder.EmbedAsync(["flight booking to Norway"], query: true, Ct))[0];
            var docs = await embedder.EmbedAsync([
                "Your trip to Oslo: departure Friday 08:15 from Arlanda, boarding pass attached.",
                "Din resa till Oslo: avgång fredag 08.15 från Arlanda.",
                "Invoice 2024-113 for consulting services, due in 30 days.",
                "Reminder: the team lunch is moved to Thursday.",
            ], query: false, Ct);
            var scores = docs.Select(d => VectorMath.Similarity(query, VectorMath.Quantize(d))).ToArray();
            Assert.Equal(384, query.Length);
            Assert.True(scores[0] > scores[2] && scores[0] > scores[3]);
            Assert.True(scores[1] > scores[2] && scores[1] > scores[3]);

            // The baseline lets the trips through and keeps the invoice and the lunch out.
            var floor = await new SemanticBaseline().FloorAsync(embedder, query, Ct);
            TestContext.Current.SendDiagnosticMessage($"scores {string.Join(", ", scores)}; floor {floor}");
            Assert.True(scores[0] > floor && scores[1] > floor, $"trips {scores[0]}, {scores[1]} vs floor {floor}");
            Assert.True(scores[2] < floor && scores[3] < floor, $"others {scores[2]}, {scores[3]} vs floor {floor}");

            // A Swedish search finds the English trip too.
            var swedish = (await embedder.EmbedAsync(["flygresa till Norge"], query: true, Ct))[0];
            var swedishScores = docs.Select(d => VectorMath.Similarity(swedish, VectorMath.Quantize(d))).ToArray();
            var swedishFloor = await new SemanticBaseline().FloorAsync(embedder, swedish, Ct);
            Assert.True(swedishScores[0] > swedishFloor, $"English trip {swedishScores[0]} vs floor {swedishFloor}");
            Assert.True(swedishScores[0] > swedishScores[2] && swedishScores[0] > swedishScores[3], string.Join(", ", swedishScores));
        }
        finally
        {
            Microsoft.ML.OnnxRuntime.OrtEnv.Instance();
            try
            {
                Directory.Delete(storage, true);
            }
            catch (IOException)
            {
                // The model file may stay mapped until the process ends.
            }
        }
    }

    private sealed class FakeEndpoint : HttpMessageHandler
    {
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        public List<(string Url, string? Authorization, JsonNode Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!;
            Requests.Add((request.RequestUri!.ToString(), request.Headers.Authorization?.ToString(), body));
            if (Status != HttpStatusCode.OK)
            {
                return new HttpResponseMessage(Status);
            }

            var inputs = body["input"]!.AsArray();
            var data = inputs.Select((input, i) => new { index = i, embedding = new[] { input!.GetValue<string>().Length, 1f, 2f } })
                .Reverse(); // Out of order: the client sorts by index.
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new { data }), Encoding.UTF8, "application/json"),
            };
        }
    }
}
