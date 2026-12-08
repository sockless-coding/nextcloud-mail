using System.Collections.Concurrent;
using System.Threading.Channels;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using Microsoft.EntityFrameworkCore;
using SocklessMail.Api.Accounts;
using SocklessMail.Api.Assistant;
using SocklessMail.Api.Data;
using SocklessMail.Api.Mail;
using SocklessMail.Api.Mailbox;
using SocklessMail.Api.OAuth;
using SocklessMail.Api.Sync;

namespace SocklessMail.Api.Search;

public sealed record SearchIndexerOptions
{
    /// <summary>How often every indexed account is brought up to date; zero or less turns the indexer off.</summary>
    public TimeSpan Interval { get; init; } = TimeSpan.FromMinutes(15);

    /// <summary>The first round after startup.</summary>
    public TimeSpan FirstDelay { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>The next pass of an account that has more to index (the first fill goes in steps).</summary>
    public TimeSpan BackfillDelay { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Messages indexed per account and pass, so one account does not hold up the others.</summary>
    public int Budget { get; init; } = 1000;

    /// <summary>Accounts indexed at the same time, each with one IMAP connection.</summary>
    public int MaxConcurrency { get; init; } = 2;
}

/// <summary>An account's indexing as far as the last pass got.</summary>
public sealed record IndexStatus(int? Pending, DateTimeOffset? LastRun, string? Error);

/// <summary>
/// Keeps the search index (<see cref="SearchIndexStore"/>) of every account up to date: every
/// <see cref="SearchIndexerOptions.Interval"/>, soon after <see cref="Request"/> (settings
/// changed), and again after <see cref="SearchIndexerOptions.BackfillDelay"/> while an account
/// has more to index. Accounts whose index is off lose their entries; with the admin's switch off
/// the whole index is emptied.
/// </summary>
public sealed class SearchIndexer(
    SearchIndexerOptions options, IServiceScopeFactory scopes, ImapConnections imap, MailLogins logins, SearchIndexStore store,
    AppSettings appSettings, TimeProvider clock, ILogger<SearchIndexer> logger) : BackgroundService
{
    private readonly Channel<Guid?> _requests = Channel.CreateUnbounded<Guid?>();
    private readonly ConcurrentDictionary<Guid, IndexStatus> _status = new();
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _running = new();

    public IndexStatus? Status(Guid accountId) => _status.GetValueOrDefault(accountId);

    /// <summary>Asks for a pass over one account soon; ignored while the indexer is off.</summary>
    public void Request(Guid accountId) => _requests.Writer.TryWrite(accountId);

    /// <summary>Asks for a round over every account soon (the admin's settings changed).</summary>
    public void RequestAll() => _requests.Writer.TryWrite(null);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (options.Interval <= TimeSpan.Zero)
        {
            return;
        }

        await Task.WhenAll(PeriodicAsync(stoppingToken), RequestsAsync(stoppingToken));
    }

    private async Task PeriodicAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(options.FirstDelay, clock, ct);
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await RunAllAsync(ct);
                }
                catch (Exception e) when (!ct.IsCancellationRequested)
                {
                    logger.LogWarning(e, "Indexing mail for search failed");
                }

                await Task.Delay(options.Interval, clock, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
    }

    private async Task RequestsAsync(CancellationToken ct)
    {
        try
        {
            await foreach (var accountId in _requests.Reader.ReadAllAsync(ct))
            {
                try
                {
                    if (accountId is { } id)
                    {
                        await RunAccountAsync(id, ct);
                    }
                    else
                    {
                        await RunAllAsync(ct);
                    }
                }
                catch (Exception e) when (!ct.IsCancellationRequested)
                {
                    logger.LogWarning(e, "Indexing mail for search failed");
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
    }

    /// <summary>One round over every account: indexes those that are on, empties those that are not.</summary>
    public async Task RunAllAsync(CancellationToken ct)
    {
        var admin = await appSettings.GetAsync(ct);
        var indexed = await store.AccountsAsync(ct);
        if (!admin.SearchIndex)
        {
            if (indexed.Count > 0)
            {
                await store.DeleteAllAsync(ct);
                _status.Clear();
            }

            return;
        }

        List<Guid> accounts;
        await using (var scope = scopes.CreateAsyncScope())
        {
            // Deliberately across users: this decides which accounts get indexed.
            accounts = await scope.ServiceProvider.GetRequiredService<MailDbContext>().Accounts.IgnoreQueryFilters()
                .Select(a => a.Id).ToListAsync(ct);
        }

        foreach (var gone in indexed.Except(accounts))
        {
            await store.DeleteAccountAsync(gone, ct);
            _status.TryRemove(gone, out _);
        }

        await Parallel.ForEachAsync(accounts,
            new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, options.MaxConcurrency), CancellationToken = ct },
            async (id, token) => await RunAccountAsync(id, token));
    }

    /// <summary>One pass over one account (or emptying its index when it is off).</summary>
    public async Task RunAccountAsync(Guid accountId, CancellationToken ct)
    {
        // A periodic round and a request may meet on one account; the second waits instead of indexing twice at once.
        var gate = _running.GetOrAdd(accountId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        var pending = 0;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<MailDbContext>();
            var account = await db.Accounts.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(a => a.Id == accountId, ct);
            if (account is null)
            {
                await store.DeleteAccountAsync(accountId, ct);
                _status.TryRemove(accountId, out _);
                return;
            }

            var own = await db.AccountIndexSettings.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(s => s.AccountId == accountId, ct);
            var settings = IndexSettings.Effective(await appSettings.GetAsync(ct), own);
            if (!settings.Enabled)
            {
                await store.DeleteAccountAsync(accountId, ct);
                _status.TryRemove(accountId, out _);
                return;
            }

            var pass = new IndexPass(store, clock, logger);
            pending = await imap.RunAsync(account, await logins.ForConnectionAsync(account, ct),
                (client, token) => pass.RunAsync(client, account, settings, options.Budget, token), ct, retry: false);
            _status[accountId] = new IndexStatus(pending, clock.GetUtcNow(), null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (CredentialUnavailableException)
        {
            logger.LogDebug("Not indexing account {AccountId}: its stored credential cannot be decrypted", accountId);
            _status[accountId] = new IndexStatus(_status.GetValueOrDefault(accountId)?.Pending, clock.GetUtcNow(), "credential");
        }
        catch (Exception e)
        {
            logger.LogInformation("Indexing account {AccountId} failed ({ExceptionType})", accountId, e.GetType().Name);
            _status[accountId] = new IndexStatus(_status.GetValueOrDefault(accountId)?.Pending, clock.GetUtcNow(), "connection");
        }
        finally
        {
            gate.Release();
        }

        if (pending > 0)
        {
            // More to index: the next step comes soon, without waiting for the next round.
            _ = Task.Delay(options.BackfillDelay, clock, ct).ContinueWith(_ => Request(accountId), TaskScheduler.Default);
        }
    }
}

/// <summary>
/// One pass over one account's folders: drops what left the index's range (deleted, moved, too
/// old, folder left out), refreshes flags, and indexes up to a budget of new messages, newest
/// first, the inbox and Sent before other folders.
/// </summary>
public sealed class IndexPass(SearchIndexStore store, TimeProvider clock, ILogger logger)
{
    private const int FetchChunk = 50;

    /// <summary>Text parts larger than this are not fetched (their headers are still indexed).</summary>
    private const int MaxTextPartBytes = 2 * 1024 * 1024;

    private static readonly Dictionary<string, int> FolderOrder = new() { ["inbox"] = 0, ["sent"] = 1, ["archive"] = 2 };

    /// <returns>Messages in range still waiting to be indexed.</returns>
    public async Task<int> RunAsync(ImapClient client, MailAccount account, EffectiveIndexSettings settings, int budget, CancellationToken ct)
    {
        var personal = client.PersonalNamespaces.Count > 0 ? client.PersonalNamespaces[0] : new FolderNamespace('/', "");
        var folders = (await client.GetFoldersAsync(personal, subscribedOnly: false, cancellationToken: ct))
            .Where(MailboxService.IsSelectable)
            .ToList();
        if (!folders.Any(f => MailboxService.IsInbox(f.FullName)))
        {
            folders.Insert(0, client.Inbox);
        }

        var included = folders
            .Select(f => (Folder: f, Key: FolderCache.Key(f.FullName), Use: FolderOrdering.SpecialUse(f)))
            .Where(f => settings.Includes(f.Key, f.Use))
            .OrderBy(f => FolderOrder.GetValueOrDefault(f.Use ?? "", 3))
            .ToList();
        var keys = included.Select(f => f.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var gone in (await store.FoldersAsync(account.Id, ct)).Where(f => !keys.Contains(f)))
        {
            await store.DeleteFolderAsync(account.Id, gone, ct);
        }

        var since = settings.Since(clock.GetUtcNow());
        var pending = 0;
        foreach (var (folder, key, _) in included)
        {
            try
            {
                var (left, used) = await FolderAsync(folder, key, account, since, budget, ct);
                pending += left;
                budget -= used;
            }
            catch (Exception e) when (e is ImapCommandException or FolderNotFoundException)
            {
                // One folder that cannot be read (deleted meanwhile, no rights) does not stop the pass.
                logger.LogInformation("Indexing a folder of account {AccountId} failed ({ExceptionType})", account.Id, e.GetType().Name);
            }
        }

        return pending;
    }

    private async Task<(int Pending, int Indexed)> FolderAsync(
        IMailFolder folder, string key, MailAccount account, DateOnly? since, int budget, CancellationToken ct)
    {
        await folder.OpenAsync(FolderAccess.ReadOnly, ct);
        var indexed = await store.FolderAsync(account.Id, key, folder.UidValidity, ct);
        if (folder.Count == 0)
        {
            await store.DeleteUidsAsync(account.Id, key, indexed.Keys.ToList(), ct);
            return (0, 0);
        }

        // By the Date header, as the lists show it; by arrival only for mail without one (imported
        // mail arrived recently but was written long ago).
        var range = since is { } day
            ? SearchQuery.SentSince(day.ToDateTime(TimeOnly.MinValue))
                .Or(SearchQuery.Not(SearchQuery.HeaderContains("Date", "")).And(SearchQuery.DeliveredAfter(day.ToDateTime(TimeOnly.MinValue))))
            : SearchQuery.All;
        var inRange = (await folder.SearchAsync(range, ct)).Select(u => u.Id).ToHashSet();
        await store.DeleteUidsAsync(account.Id, key, indexed.Keys.Where(u => !inRange.Contains(u)).ToList(), ct);

        // Flags change on other devices too.
        var known = indexed.Keys.Where(inRange.Contains).Select(u => new UniqueId(folder.UidValidity, u)).ToList();
        var changed = new List<(uint, IndexedFlags)>();
        foreach (var chunk in known.Chunk(1000))
        {
            foreach (var s in await folder.FetchAsync(chunk, MessageSummaryItems.UniqueId | MessageSummaryItems.Flags, ct))
            {
                var flags = Flags(s.Flags);
                if (indexed[s.UniqueId.Id] != flags)
                {
                    changed.Add((s.UniqueId.Id, flags));
                }
            }
        }

        await store.UpdateFlagsAsync(account.Id, key, changed, ct);

        var missing = inRange.Where(u => !indexed.ContainsKey(u)).OrderDescending().ToList();
        var take = missing.Take(Math.Max(0, budget)).ToList();
        foreach (var chunk in take.Chunk(FetchChunk))
        {
            var summaries = await folder.FetchAsync(chunk.Select(u => new UniqueId(folder.UidValidity, u)).ToList(),
                FolderCache.ListRequest(FolderCache.ListItems | MessageSummaryItems.BodyStructure), ct);
            var messages = new List<IndexedMessage>(summaries.Count);
            foreach (var s in summaries)
            {
                messages.Add(await ToIndexedAsync(folder, key, account, s, ct));
            }

            await store.AddAsync(messages, ct);
        }

        return (missing.Count - take.Count, take.Count);
    }

    private static async Task<IndexedMessage> ToIndexedAsync(IMailFolder folder, string key, MailAccount account, IMessageSummary s, CancellationToken ct)
    {
        var security = Crypto.SecurityParts.Kind(s);
        var encrypted = security == "encrypted";
        var body = "";
        var tooLarge = (s.TextBody?.Octets ?? 0) > MaxTextPartBytes || (s.HtmlBody?.Octets ?? 0) > MaxTextPartBytes;
        if (!encrypted && !tooLarge)
        {
            try
            {
                var (text, _) = await MailboxService.BodiesAsync(folder, s.UniqueId, s, ct);
                body = AssistantInput.WithoutQuotes(text);
            }
            catch (Exception e) when (e is ImapCommandException or FormatException or MimeKit.ParseException)
            {
                // A part the server or MimeKit cannot give: the headers are indexed all the same.
            }
        }

        var flags = Flags(s.Flags);
        return new IndexedMessage(
            account.OwnerUserId,
            account.Id,
            key,
            folder.UidValidity,
            s.UniqueId.Id,
            s.Envelope?.Date ?? s.InternalDate ?? DateTimeOffset.UnixEpoch,
            flags.Seen,
            flags.Flagged,
            flags.Answered,
            Crypto.SecurityParts.HasAttachments(s),
            (long)(s.Size ?? 0),
            encrypted,
            s.Envelope?.Subject ?? "",
            AddressDto.From(s.Envelope?.From),
            AddressDto.From(s.Envelope?.To),
            MessagePreview.Normalize(s.PreviewText),
            s.Envelope?.MessageId?.Trim('<', '>'),
            body);
    }

    private static IndexedFlags Flags(MessageFlags? flags) => new(
        flags?.HasFlag(MessageFlags.Seen) == true, flags?.HasFlag(MessageFlags.Flagged) == true, flags?.HasFlag(MessageFlags.Answered) == true);
}
