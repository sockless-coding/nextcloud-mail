using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Microsoft.ML.Tokenizers;
using SocklessMail.Api.Data;

namespace SocklessMail.Api.Search;

/// <summary>Turns text into vectors whose closeness says how alike the texts' meanings are.</summary>
public interface IEmbedder
{
    /// <summary>
    /// What made the vectors: vectors of another identity are not comparable, so a change means
    /// embedding everything again.
    /// </summary>
    string Identity { get; }

    /// <summary>One unit-length vector per text. <paramref name="query"/>: the texts are searches, not documents.</summary>
    Task<float[][]> EmbedAsync(IReadOnlyList<string> texts, bool query, CancellationToken ct);
}

/// <summary>Searching by meaning as the admin set it up (Administration → Search index).</summary>
/// <param name="Source">"builtin" or "endpoint".</param>
public sealed record SemanticSettingsDto(
    bool Enabled, string Source, string? EndpointUrl, string? EndpointModel, bool HasEndpointKey, string? QueryPrefix, string? DocumentPrefix);

/// <param name="EndpointKey">null keeps the stored key, "" removes it.</param>
public sealed record SemanticSettingsInput(
    bool? Enabled, string? Source, string? EndpointUrl, string? EndpointModel, string? EndpointKey, string? QueryPrefix, string? DocumentPrefix);

/// <summary>For admins: whether vectors can be made now, and how far embedding got.</summary>
/// <param name="Model">The built-in model: "missing", "downloading", "ready" or "failed".</param>
public sealed record SemanticStatusDto(string Model, double? Progress, string? Error, bool Ready, int Vectors, int Messages);

/// <summary>
/// Searching by meaning: off unless the admin turns it on (and then only for accounts whose users
/// turn it on). The endpoint's key is kept encrypted with the app's key ring.
/// </summary>
public sealed class SemanticSettings(AppSettings appSettings, IDataProtectionProvider protection)
{
    public const string BuiltIn = "builtin";
    public const string Endpoint = "endpoint";

    private const string EnabledKey = "semantic_search";
    private const string SourceKey = "semantic_source";
    private const string UrlKey = "semantic_endpoint_url";
    private const string ModelKey = "semantic_endpoint_model";
    private const string ApiKeyKey = "semantic_endpoint_key";
    private const string QueryPrefixKey = "semantic_query_prefix";
    private const string DocumentPrefixKey = "semantic_document_prefix";

    private IDataProtector Protector => protection.CreateProtector("SocklessMail.EmbeddingEndpointKey.v1");

    public async Task<SemanticSettingsDto> GetAsync(CancellationToken ct) => new(
        await appSettings.ValueAsync(EnabledKey, ct) == "true",
        await appSettings.ValueAsync(SourceKey, ct) == Endpoint ? Endpoint : BuiltIn,
        await appSettings.ValueAsync(UrlKey, ct),
        await appSettings.ValueAsync(ModelKey, ct),
        !string.IsNullOrEmpty(await appSettings.ValueAsync(ApiKeyKey, ct)),
        await appSettings.ValueAsync(QueryPrefixKey, ct),
        await appSettings.ValueAsync(DocumentPrefixKey, ct));

    public async Task<string?> EndpointKeyAsync(CancellationToken ct)
    {
        var stored = await appSettings.ValueAsync(ApiKeyKey, ct);
        try
        {
            return string.IsNullOrEmpty(stored) ? null : Protector.Unprotect(stored);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    /// <exception cref="Mailbox.MailboxValidationException">A setting that cannot work.</exception>
    public async Task<SemanticSettingsDto> SaveAsync(SemanticSettingsInput input, CancellationToken ct)
    {
        var current = await GetAsync(ct);
        var source = input.Source ?? current.Source;
        if (source is not (BuiltIn or Endpoint))
        {
            throw new Mailbox.MailboxValidationException("source", L.T("Choose the built-in model or an endpoint."));
        }

        var url = input.EndpointUrl is null ? current.EndpointUrl : input.EndpointUrl.Trim();
        if (!string.IsNullOrEmpty(url)
            && (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(uri.UserInfo)))
        {
            throw new Mailbox.MailboxValidationException("endpointUrl", L.T("Enter the endpoint's address, like https://example.com/v1."));
        }

        var model = input.EndpointModel is null ? current.EndpointModel : input.EndpointModel.Trim();
        // An endpoint without address or model is allowed while the admin fills the form: nothing is embedded until both are there.
        var enabled = input.Enabled ?? current.Enabled;

        foreach (var (field, value) in new[] { ("endpointModel", model), ("queryPrefix", input.QueryPrefix), ("documentPrefix", input.DocumentPrefix) })
        {
            if (value is { Length: > 200 })
            {
                throw new Mailbox.MailboxValidationException(field, L.T("Use at most {max} characters.", ("max", 200)));
            }
        }

        var values = new Dictionary<string, string?>
        {
            [EnabledKey] = enabled ? "true" : "false",
            [SourceKey] = source,
            [UrlKey] = string.IsNullOrEmpty(url) ? null : url,
            [ModelKey] = string.IsNullOrEmpty(model) ? null : model,
            [QueryPrefixKey] = input.QueryPrefix is null ? current.QueryPrefix : input.QueryPrefix.Length == 0 ? null : input.QueryPrefix,
            [DocumentPrefixKey] = input.DocumentPrefix is null ? current.DocumentPrefix : input.DocumentPrefix.Length == 0 ? null : input.DocumentPrefix,
        };
        if (input.EndpointKey is { } key)
        {
            values[ApiKeyKey] = key.Length == 0 ? null : Protector.Protect(key);
        }

        await appSettings.SaveValuesAsync(values, ct);
        return await GetAsync(ct);
    }
}

/// <summary>
/// The built-in model's files: multilingual-e5-small (MIT, intfloat; ONNX int8 export by Xenova),
/// downloaded once into the app's storage when the admin chooses it, at a pinned revision and
/// checked against pinned SHA-256 sums.
/// </summary>
public sealed class BuiltInModel(SocklessMailOptions options, IHttpClientFactory http, ILogger<BuiltInModel> logger)
{
    public const string HttpClientName = "models";
    public const string Revision = "761b726dd34fb83930e26aab4e9ac3899aa1fa78";
    public const string Identity = "builtin:multilingual-e5-small@761b726";

    private static readonly (string Path, string File, string Sha256, long Size)[] Files =
    [
        ("onnx/model_quantized.onnx", "model_quantized.onnx", "f80102d3f2a1229f387d3c81909990d8945513e347b0eab049f7de3c6f98c193", 118_308_185),
        ("sentencepiece.bpe.model", "sentencepiece.bpe.model", "cfc8146abe2a0488e9e2a0c56de7952f7c11ab059eca145a0a727afce0db2865", 5_069_051),
    ];

    private readonly SemaphoreSlim _download = new(1, 1);
    private volatile string _state = "missing";
    private double? _progress;
    private string? _error;

    public string Directory => Path.Combine(options.StorageDirectory, "models", "multilingual-e5-small-" + Revision[..7]);

    public string ModelPath => Path.Combine(Directory, Files[0].File);

    public string TokenizerPath => Path.Combine(Directory, Files[1].File);

    public bool IsReady => Files.All(f => File.Exists(Path.Combine(Directory, f.File)));

    public (string State, double? Progress, string? Error) Status() =>
        IsReady ? ("ready", null, null) : (_state == "ready" ? "missing" : _state, _progress, _error);

    /// <summary>Starts the download unless the files are there or it runs already.</summary>
    public void EnsureStarted()
    {
        if (!IsReady && _state != "downloading")
        {
            _ = Task.Run(() => DownloadAsync(CancellationToken.None));
        }
    }

    public async Task DownloadAsync(CancellationToken ct)
    {
        if (!await _download.WaitAsync(0, ct))
        {
            return;
        }

        try
        {
            _state = "downloading";
            _error = null;
            System.IO.Directory.CreateDirectory(Directory);
            var client = http.CreateClient(HttpClientName);
            var total = Files.Sum(f => f.Size);
            long done = 0;
            foreach (var (path, file, sha256, size) in Files)
            {
                var target = Path.Combine(Directory, file);
                if (File.Exists(target))
                {
                    done += size;
                    continue;
                }

                var partial = target + ".part";
                using (var response = await client.GetAsync(
                           $"https://huggingface.co/Xenova/multilingual-e5-small/resolve/{Revision}/{path}", HttpCompletionOption.ResponseHeadersRead, ct))
                {
                    response.EnsureSuccessStatusCode();
                    await using var source = await response.Content.ReadAsStreamAsync(ct);
                    await using var output = File.Create(partial);
                    var buffer = new byte[1 << 16];
                    int read;
                    while ((read = await source.ReadAsync(buffer, ct)) > 0)
                    {
                        await output.WriteAsync(buffer.AsMemory(0, read), ct);
                        done += read;
                        if (done > total + (1 << 20))
                        {
                            throw new InvalidDataException("The download is larger than the model.");
                        }

                        _progress = Math.Min(1, (double)done / total);
                    }
                }

                await using (var check = File.OpenRead(partial))
                {
                    var actual = Convert.ToHexStringLower(await SHA256.HashDataAsync(check, ct));
                    if (actual != sha256)
                    {
                        File.Delete(partial);
                        throw new InvalidDataException($"{file} does not have the expected checksum.");
                    }
                }

                File.Move(partial, target, overwrite: true);
            }

            _state = "ready";
            _progress = null;
            logger.LogInformation("The built-in embedding model is downloaded");
        }
        catch (Exception e) when (e is HttpRequestException or IOException or InvalidDataException or TaskCanceledException)
        {
            _state = "failed";
            _error = e.Message;
            logger.LogWarning("Downloading the built-in embedding model failed ({ExceptionType}: {Message})", e.GetType().Name, e.Message);
        }
        finally
        {
            _download.Release();
        }
    }
}

/// <summary>
/// multilingual-e5-small, run in-process with ONNX Runtime (one text at a time, two threads):
/// texts are prefixed "query: " or "passage: " as the model was trained, cut to 512 tokens,
/// mean-pooled and normalized.
/// </summary>
public sealed class BuiltInEmbedder(BuiltInModel model) : IEmbedder, IDisposable
{
    private const int MaxTokens = 512;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private InferenceSession? _session;
    private Tokenizer? _tokenizer;

    public string Identity => BuiltInModel.Identity;

    public async Task<float[][]> EmbedAsync(IReadOnlyList<string> texts, bool query, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            return await Task.Run(() =>
            {
                Load();
                return texts.Select(t =>
                {
                    ct.ThrowIfCancellationRequested();
                    return Embed((query ? "query: " : "passage: ") + t);
                }).ToArray();
            }, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    private void Load()
    {
        if (_session is not null)
        {
            return;
        }

        if (!model.IsReady)
        {
            throw new EmbeddingUnavailableException(L.T("The built-in model is not downloaded yet."));
        }

        using (var stream = File.OpenRead(model.TokenizerPath))
        {
            _tokenizer = SentencePieceTokenizer.Create(stream, false, false);
        }

        _session = new InferenceSession(model.ModelPath, new Microsoft.ML.OnnxRuntime.SessionOptions { IntraOpNumThreads = 2, InterOpNumThreads = 1 });
    }

    private float[] Embed(string text)
    {
        // XLM-R ids as the model knows them: <s>=0, </s>=2, <unk>=3, SentencePiece ids shifted by one.
        var pieces = _tokenizer!.EncodeToIds(text).Take(MaxTokens - 2).Select(i => i == 0 ? 3L : i + 1L);
        long[] ids = [0, .. pieces, 2];
        var shape = new[] { 1, ids.Length };
        var inputs = new List<NamedOnnxValue>
        {
            NamedOnnxValue.CreateFromTensor("input_ids", new DenseTensor<long>(ids, shape)),
            NamedOnnxValue.CreateFromTensor("attention_mask", new DenseTensor<long>(Enumerable.Repeat(1L, ids.Length).ToArray(), shape)),
        };
        if (_session!.InputMetadata.ContainsKey("token_type_ids"))
        {
            inputs.Add(NamedOnnxValue.CreateFromTensor("token_type_ids", new DenseTensor<long>(new long[ids.Length], shape)));
        }

        using var results = _session.Run(inputs);
        var hidden = results[0].AsTensor<float>();
        var dimensions = hidden.Dimensions[2];
        var vector = new float[dimensions];
        for (var t = 0; t < ids.Length; t++)
        {
            for (var d = 0; d < dimensions; d++)
            {
                vector[d] += hidden[0, t, d];
            }
        }

        return VectorMath.Normalize(vector);
    }

    public void Dispose() => _session?.Dispose();
}

/// <summary>
/// An OpenAI-compatible <c>POST {url}/embeddings</c> (OpenAI, Ollama, LocalAI, vLLM, …) that the
/// admin set up. Mail text goes to that service.
/// </summary>
public sealed class EndpointEmbedder(HttpClient client, string url, string model, string? apiKey, string? queryPrefix, string? documentPrefix) : IEmbedder
{
    public const string HttpClientName = "embeddings";
    private const int Batch = 32;

    public string Identity => $"endpoint:{url}|{model}|{documentPrefix}";

    public async Task<float[][]> EmbedAsync(IReadOnlyList<string> texts, bool query, CancellationToken ct)
    {
        var result = new List<float[]>(texts.Count);
        foreach (var batch in texts.Chunk(Batch))
        {
            var prefix = (query ? queryPrefix : documentPrefix) ?? "";
            using var request = new HttpRequestMessage(HttpMethod.Post, url.TrimEnd('/') + "/embeddings")
            {
                Content = JsonContent.Create(new { model, input = batch.Select(t => prefix + t).ToArray() }),
            };
            if (!string.IsNullOrEmpty(apiKey))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            }

            JsonNode? answer;
            try
            {
                using var response = await client.SendAsync(request, ct);
                if (!response.IsSuccessStatusCode)
                {
                    throw new EmbeddingUnavailableException(L.T("The endpoint answered {status}.", ("status", (int)response.StatusCode)));
                }

                answer = await response.Content.ReadFromJsonAsync<JsonNode>(ct);
            }
            catch (Exception e) when (e is HttpRequestException or JsonException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                throw new EmbeddingUnavailableException(L.T("The endpoint could not be reached ({error}).", ("error", e.Message)));
            }

            var data = answer?["data"]?.AsArray().OrderBy(d => d?["index"]?.GetValue<int>() ?? 0).ToList();
            if (data is null || data.Count != batch.Length)
            {
                throw new EmbeddingUnavailableException(L.T("The endpoint's answer has no embeddings."));
            }

            foreach (var item in data)
            {
                var vector = item?["embedding"]?.AsArray().Select(v => v!.GetValue<float>()).ToArray();
                if (vector is not { Length: > 0 })
                {
                    throw new EmbeddingUnavailableException(L.T("The endpoint's answer has no embeddings."));
                }

                result.Add(VectorMath.Normalize(vector));
            }
        }

        return [.. result];
    }
}

public sealed class EmbeddingUnavailableException(string message) : Exception(message);

/// <summary>
/// How close a search is to mail that says nothing in particular: its median closeness to a few
/// bland sentences in several languages, embedded once per embedder. Embedding models give every pair of texts some
/// closeness, in a band of their own; a message must be clearly closer than this baseline to
/// count by its meaning, whatever the model.
/// </summary>
public sealed class SemanticBaseline
{
    /// <summary>How much closer than the baseline a message must be.</summary>
    public const float Margin = 0.02f;

    /// <summary>The same two bland sentences in five languages: no language weighs more than another.</summary>
    private static readonly string[] Bland =
    [
        "Thank you for your message.", "Please find the details below.",
        "Tack för ditt meddelande.", "Se detaljerna nedan.",
        "Vielen Dank für Ihre Nachricht.", "Die Einzelheiten finden Sie unten.",
        "Merci pour votre message.", "Vous trouverez les détails ci-dessous.",
        "Gracias por su mensaje.", "Encontrará los detalles a continuación.",
    ];

    private readonly SemaphoreSlim _gate = new(1, 1);
    private (string Identity, float[][] Vectors)? _references;

    /// <summary>The closeness a message must exceed for this search's meaning.</summary>
    public async Task<float> FloorAsync(IEmbedder embedder, float[] meaning, CancellationToken ct)
    {
        var references = _references;
        if (references?.Identity != embedder.Identity)
        {
            await _gate.WaitAsync(ct);
            try
            {
                references = _references;
                if (references?.Identity != embedder.Identity)
                {
                    _references = references = (embedder.Identity, await embedder.EmbedAsync(Bland, query: false, ct));
                }
            }
            finally
            {
                _gate.Release();
            }
        }

        // The median, not the highest: a search is close to bland text in its own language, and
        // that closeness would shut out matches in other languages.
        var scores = references.Value.Vectors.Select(r => System.Numerics.Tensors.TensorPrimitives.Dot<float>(meaning, r)).Order().ToArray();
        return (scores[(scores.Length - 1) / 2] + scores[scores.Length / 2]) / 2 + Margin;
    }
}

/// <summary>The embedder for the admin's current choice, or null while searching by meaning is off.</summary>
public sealed class Embedders(SemanticSettings settings, BuiltInModel model, BuiltInEmbedder builtIn, IHttpClientFactory http)
{
    public async Task<IEmbedder?> CurrentAsync(CancellationToken ct)
    {
        var current = await settings.GetAsync(ct);
        if (!current.Enabled)
        {
            return null;
        }

        if (current.Source == SemanticSettings.BuiltIn)
        {
            model.EnsureStarted();
            return model.IsReady ? builtIn : null;
        }

        return string.IsNullOrEmpty(current.EndpointUrl) || string.IsNullOrEmpty(current.EndpointModel)
            ? null
            : new EndpointEmbedder(http.CreateClient(EndpointEmbedder.HttpClientName), current.EndpointUrl, current.EndpointModel,
                await settings.EndpointKeyAsync(ct), current.QueryPrefix, current.DocumentPrefix);
    }
}

public static class VectorMath
{
    public static float[] Normalize(float[] vector)
    {
        var norm = MathF.Sqrt(System.Numerics.Tensors.TensorPrimitives.SumOfSquares<float>(vector));
        if (norm > 0)
        {
            System.Numerics.Tensors.TensorPrimitives.Divide(vector, norm, vector);
        }

        return vector;
    }

    /// <summary>A unit vector as stored: its largest magnitude as a float, then each value as a signed byte of it.</summary>
    public static byte[] Quantize(float[] vector)
    {
        // MaxMagnitude keeps the sign of the element it finds.
        var max = MathF.Abs(System.Numerics.Tensors.TensorPrimitives.MaxMagnitude<float>(vector));
        var scale = max > 0 ? max / 127f : 1f;
        var bytes = new byte[4 + vector.Length];
        BitConverter.TryWriteBytes(bytes.AsSpan(0, 4), scale);
        for (var i = 0; i < vector.Length; i++)
        {
            bytes[4 + i] = unchecked((byte)(sbyte)Math.Clamp(MathF.Round(vector[i] / scale), -127, 127));
        }

        return bytes;
    }

    /// <summary>The cosine of a query (unit length) and a stored vector; NaN when their lengths differ.</summary>
    public static float Similarity(float[] query, ReadOnlySpan<byte> stored)
    {
        if (stored.Length != query.Length + 4)
        {
            return float.NaN;
        }

        var scale = BitConverter.ToSingle(stored[..4]);
        var values = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, sbyte>(stored[4..]);
        var sum = 0f;
        for (var i = 0; i < query.Length; i++)
        {
            sum += query[i] * values[i];
        }

        return sum * scale;
    }
}
