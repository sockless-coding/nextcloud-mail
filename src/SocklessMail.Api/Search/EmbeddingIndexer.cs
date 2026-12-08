using System.Text;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using SocklessMail.Api.Data;

namespace SocklessMail.Api.Search;

public sealed record EmbeddingIndexerOptions
{
    /// <summary>How often to look for messages without vectors; zero or less turns the embedder off.</summary>
    public TimeSpan Interval { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>Messages embedded per batch (one call to the model or endpoint per batch).</summary>
    public int Batch { get; init; } = 16;

    /// <summary>Pause between batches, so the built-in model leaves the CPU to the rest of the app.</summary>
    public TimeSpan Pause { get; init; } = TimeSpan.FromMilliseconds(200);
}

/// <summary>
/// Gives indexed messages vectors (phase 29c), for the accounts whose users turned searching by
/// meaning on: newest first, in batches, until none is left. Vectors of another embedder are
/// dropped first (the admin changed the model or endpoint), those of accounts no longer opted in
/// are dropped, and with searching by meaning off all vectors go.
/// </summary>
public sealed class EmbeddingIndexer(
    EmbeddingIndexerOptions options, IServiceScopeFactory scopes, SearchIndexStore store, AppSettings appSettings,
    TimeProvider clock, ILogger<EmbeddingIndexer> logger) : BackgroundService
{
    /// <summary>Text per chunk, in characters (about 300 tokens).</summary>
    public const int ChunkLength = 1200;

    /// <summary>Chunks per message: the start of long mail carries its meaning.</summary>
    public const int MaxChunks = 4;

    private readonly Channel<bool> _pokes = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

    /// <summary>The last failure (the endpoint could not be reached, …); null after a round that worked.</summary>
    public string? LastError { get; private set; }

    /// <summary>Asks for a round soon (settings changed).</summary>
    public void Poke() => _pokes.Writer.TryWrite(true);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (options.Interval <= TimeSpan.Zero)
        {
            return;
        }

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await RunAsync(stoppingToken);
                }
                catch (Exception e) when (!stoppingToken.IsCancellationRequested)
                {
                    LastError = e.Message;
                    logger.LogWarning(e, "Embedding mail for search failed");
                }

                using var wait = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                wait.CancelAfter(options.Interval);
                try
                {
                    await _pokes.Reader.ReadAsync(wait.Token);
                }
                catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
                {
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>One round: brings the vectors in line with the settings and embeds what is missing.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var embedders = scope.ServiceProvider.GetRequiredService<Embedders>();
        var semantic = await scope.ServiceProvider.GetRequiredService<SemanticSettings>().GetAsync(ct);
        if (!semantic.Enabled)
        {
            if (await store.VectorIdentityAsync(ct) is { Length: > 0 })
            {
                await store.ResetVectorsAsync("", ct);
            }

            LastError = null;
            return;
        }

        var embedder = await embedders.CurrentAsync(ct);
        if (embedder is null)
        {
            // The built-in model is still downloading, or the endpoint is not set up.
            return;
        }

        if (await store.VectorIdentityAsync(ct) != embedder.Identity)
        {
            await store.ResetVectorsAsync(embedder.Identity, ct);
        }

        var admin = await appSettings.GetAsync(ct);
        var db = scope.ServiceProvider.GetRequiredService<MailDbContext>();
        // Deliberately across users: this decides which accounts get vectors.
        var opted = await db.AccountIndexSettings.IgnoreQueryFilters().AsNoTracking().Where(s => s.Semantic).ToListAsync(ct);
        var accounts = opted.Where(s => IndexSettings.Effective(admin, s).Enabled).Select(s => s.AccountId).ToHashSet();
        foreach (var stale in (await store.EmbeddedAccountsAsync(ct)).Where(a => !accounts.Contains(a)))
        {
            await store.DeleteVectorsAsync(stale, ct);
        }

        while (!ct.IsCancellationRequested)
        {
            var pending = await store.PendingEmbeddingAsync(accounts, options.Batch, ct);
            if (pending.Count == 0)
            {
                break;
            }

            var chunks = pending.Select(p => Chunks(p.Subject, p.Body)).ToList();
            var vectors = await embedder.EmbedAsync(chunks.SelectMany(c => c).ToList(), query: false, ct);
            var next = 0;
            var rows = new List<(long, IReadOnlyList<byte[]>)>(pending.Count);
            for (var i = 0; i < pending.Count; i++)
            {
                rows.Add((pending[i].Id, chunks[i].Select(_ => VectorMath.Quantize(vectors[next++])).ToList()));
            }

            await store.SaveVectorsAsync(rows, ct);
            LastError = null;
            await Task.Delay(options.Pause, clock, ct);
        }
    }

    /// <summary>
    /// A message's text in chunks of about <see cref="ChunkLength"/> characters, cut at paragraph or
    /// sentence ends where possible; the subject leads the first. At most <see cref="MaxChunks"/>;
    /// none for a message without text.
    /// </summary>
    public static List<string> Chunks(string subject, string body)
    {
        var text = (subject.Trim() + "\n\n" + body.Trim()).Trim();
        var chunks = new List<string>();
        var current = new StringBuilder();
        foreach (var paragraph in text.Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var rest = paragraph;
            while (rest.Length > 0 && chunks.Count < MaxChunks)
            {
                var room = ChunkLength - current.Length;
                if (rest.Length <= room)
                {
                    current.Append(rest).Append("\n\n");
                    rest = "";
                    continue;
                }

                if (current.Length > 0 && (rest.Length <= ChunkLength || room < ChunkLength / 4))
                {
                    chunks.Add(current.ToString().Trim());
                    current.Clear();
                    continue;
                }

                // A paragraph longer than a chunk: cut after the last sentence end that fits.
                var cut = rest.LastIndexOfAny(['.', '!', '?', '\n'], Math.Min(rest.Length, room) - 1);
                cut = cut < room / 2 ? room : cut + 1;
                current.Append(rest[..cut]);
                chunks.Add(current.ToString().Trim());
                current.Clear();
                rest = rest[cut..].TrimStart();
            }
        }

        if (current.Length > 0 && chunks.Count < MaxChunks)
        {
            chunks.Add(current.ToString().Trim());
        }

        return chunks.Where(c => c.Length > 0).ToList();
    }
}
