using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MailKit;
using Microsoft.Extensions.DependencyInjection;
using MimeKit;
using SocklessMail.Api.Search;
using static SocklessMail.IntegrationTests.MailApp;

namespace SocklessMail.IntegrationTests;

/// <summary>Searching by meaning (phase 29c) with an embedding endpoint: opted in per account, filled by the embedder, merged into the search.</summary>
public sealed class SemanticSearchTests : IDisposable
{
    private readonly DovecotFixture _dovecot;
    private readonly ConceptEmbeddings _endpoint = new();
    private readonly MailApp _app;
    private CancellationToken Ct => TestContext.Current.CancellationToken;

    public SemanticSearchTests(DovecotFixture dovecot)
    {
        _dovecot = dovecot;
        _app = new MailApp(services => services.AddHttpClient(EndpointEmbedder.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => _endpoint));
    }

    public void Dispose() => _app.Dispose();

    private static MimeMessage Message(string subject, string body)
    {
        var message = new MimeMessage { Subject = subject, Date = DateTimeOffset.UtcNow.AddDays(-1), Body = new TextPart("plain") { Text = body } };
        message.From.Add(new MailboxAddress("Dana", "dana@example.test"));
        message.To.Add(new MailboxAddress("", "someone@example.test"));
        return message;
    }

    [Fact]
    public async Task Mail_is_found_by_meaning_once_the_user_opts_in()
    {
        var user = DovecotFixture.NewUser();
        var marker = $"z{Guid.NewGuid():N}"[..8];
        using (var imap = await _dovecot.ConnectAsync(user))
        {
            await imap.Inbox.AppendAsync(Message($"Oslo {marker}", "Your flight leaves Friday, boarding pass attached."), MessageFlags.None, Ct);
            await imap.Inbox.AppendAsync(Message($"Numbers {marker}", "The invoice for March, payment due."), MessageFlags.None, Ct);
            await imap.Inbox.AppendAsync(Message($"Plans {marker}", "Lunch on Thursday?"), MessageFlags.None, Ct);
        }

        var client = _app.ClientAs("meaning");
        var account = await AddAccountAsync(client, _dovecot, user);
        await _app.Services.GetRequiredService<SearchIndexer>().RunAccountAsync(account, Ct);
        await _app.Services.GetRequiredService<SemanticSettings>().SaveAsync(
            new SemanticSettingsInput(true, SemanticSettings.Endpoint, "http://embed.test/v1", "concepts", "secret", null, null), Ct);
        var embedder = _app.Services.GetRequiredService<EmbeddingIndexer>();

        async Task<JsonElement> Search(string query, string extra = "") =>
            await Json(await client.GetAsync($"/api/search?q={Uri.EscapeDataString(query)}{extra}", Ct));
        string?[] Subjects(JsonElement result) =>
            result.GetProperty("hits").EnumerateArray().Select(h => h.GetProperty("message").GetProperty("subject").GetString()).ToArray();

        // Not opted in: no vectors are made, the words alone count.
        await embedder.RunAsync(Ct);
        Assert.Equal(0, (await _app.Services.GetRequiredService<SearchIndexStore>().EmbeddedCountAsync(account, Ct)).Embedded);
        var words = await Search("travel");
        Assert.Empty(Subjects(words));
        Assert.False(words.GetProperty("semantic").GetBoolean());

        var state = await Json(await client.PutAsJsonAsync($"/api/accounts/{account}/search-index",
            new { enabled = true, months = (int?)null, excludedUses = (string[]?)null, excludedFolders = Array.Empty<string>(), semantic = true }, Ct));
        Assert.True(state.GetProperty("semanticAvailable").GetBoolean());
        Assert.Equal("embed.test", state.GetProperty("semanticHost").GetString());
        await embedder.RunAsync(Ct);
        Assert.Equal(3, (await Json(await client.GetAsync($"/api/accounts/{account}/search-index", Ct))).GetProperty("embedded").GetInt32());
        Assert.All(_endpoint.Authorizations, a => Assert.Equal("Bearer secret", a));

        // "travel" is in no message: the flight is found by its meaning, best match first.
        var meaning = await Search("travel");
        Assert.True(meaning.GetProperty("semantic").GetBoolean());
        Assert.Equal("relevance", meaning.GetProperty("sort").GetString());
        Assert.Equal([$"Oslo {marker}"], Subjects(meaning));
        // A description from the Assistant is what the search is about.
        Assert.Equal([$"Numbers {marker}"], Subjects(await Search($"{marker} OR nothing", $"&about={Uri.EscapeDataString("the bill I have to pay")}&sort=relevance")).Take(1));

        // Another endpoint model: the vectors are made again.
        await _app.Services.GetRequiredService<SemanticSettings>().SaveAsync(
            new SemanticSettingsInput(null, null, null, "concepts-2", null, null, null), Ct);
        await embedder.RunAsync(Ct);
        Assert.Equal(3, (await _app.Services.GetRequiredService<SearchIndexStore>().EmbeddedCountAsync(account, Ct)).Embedded);
        Assert.StartsWith("endpoint:http://embed.test/v1|concepts-2", await _app.Services.GetRequiredService<SearchIndexStore>().VectorIdentityAsync(Ct));

        // Opted out again: the vectors go.
        await Json(await client.PutAsJsonAsync($"/api/accounts/{account}/search-index",
            new { enabled = true, months = (int?)null, excludedUses = (string[]?)null, excludedFolders = Array.Empty<string>(), semantic = false }, Ct));
        await embedder.RunAsync(Ct);
        Assert.Equal(0, (await _app.Services.GetRequiredService<SearchIndexStore>().EmbeddedCountAsync(account, Ct)).Embedded);
        Assert.Empty(Subjects(await Search("travel")));
    }

    /// <summary>Like dev/ai-stub.mjs: a word count over a few concepts, the rest hashed.</summary>
    private sealed class ConceptEmbeddings : HttpMessageHandler
    {
        private static readonly string[][] Concepts =
        [
            ["flight", "flights", "trip", "travel", "journey", "boarding", "resa", "flyg", "airport"],
            ["invoice", "bill", "payment", "faktura", "receipt", "pay"],
            ["lunch", "dinner", "meal", "restaurant", "lunchen"],
            ["contract", "agreement", "lease", "avtal", "signed"],
        ];

        public List<string?> Authorizations { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Authorizations.Add(request.Headers.Authorization?.ToString());
            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!;
            var data = body["input"]!.AsArray().Select((input, index) => new { index, embedding = Embed(input!.GetValue<string>()) });
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new { data }), Encoding.UTF8, "application/json"),
            };
        }

        private static float[] Embed(string text)
        {
            var vector = new float[32];
            foreach (var word in text.ToLowerInvariant().Split(Array.Empty<char>().Concat(" .,?!:;\n\t\"'()".ToCharArray()).ToArray(), StringSplitOptions.RemoveEmptyEntries))
            {
                var concept = Array.FindIndex(Concepts, c => c.Contains(word));
                if (concept >= 0)
                {
                    vector[concept] += 3;
                }
                else
                {
                    var hash = word.Aggregate(0u, (h, c) => unchecked(h * 31 + c));
                    vector[Concepts.Length + (int)(hash % (uint)(32 - Concepts.Length))] += 1;
                }
            }

            return vector;
        }
    }
}
