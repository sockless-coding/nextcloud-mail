using System.Collections.Concurrent;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using Microsoft.EntityFrameworkCore;
using SocklessMail.Api.Accounts;
using SocklessMail.Api.Bimi;
using SocklessMail.Api.Data;
using SocklessMail.Api.Mailbox;
using SocklessMail.Api.Tags;

namespace SocklessMail.Api.Sync;

/// <summary>
/// What changed in a folder after a client's token: messages added or changed (newest first) and
/// ids removed. <see cref="Reset"/> means the token is too old (or from before the window was
/// rebuilt) and the client must reload the list.
/// </summary>
public sealed record FolderChanges(
    long Token, uint UidValidity, int Total, int? Unread, bool Reset,
    IReadOnlyList<MessageSummaryDto> Messages, IReadOnlyList<string> Removed);

/// <summary>
/// The local header cache of IMAP folders (see <see cref="CachedFolder"/>) and the sync that keeps
/// it current. A sync first reads everything it needs from the server and only then writes the
/// database in one transaction, so a connection that breaks halfway leaves the cache untouched
/// and the sync can simply run again. How it finds changes depends on the server:
/// <list type="bullet">
/// <item>QRESYNC: <c>UID FETCH … (CHANGEDSINCE m VANISHED)</c> returns changed flags and removed UIDs.</item>
/// <item>CONDSTORE: <c>CHANGEDSINCE</c> for flags; a <c>UID SEARCH</c> over the window finds removals,
/// and only when the message count or UIDNEXT moved.</item>
/// <item>Neither: the flags of the whole window are fetched and compared.</item>
/// </list>
/// Callers hold the folder's <see cref="SyncLocks"/> lock around every method that writes. Every
/// write that a client's list or counts would show is pushed to the owner's open tabs.
/// </summary>
public sealed class FolderCache(
    MailDbContext db, TimeProvider clock, MailPush push, BimiSenders bimi, TagIndex tags, ConversationIndex conversations, ILogger<FolderCache> logger)
{
    /// <summary>More new messages than this since the last sync: rebuild the window from the newest page instead.</summary>
    public const int MaxNewMessages = 500;

    /// <summary>More changes than this since a client's token: the client reloads instead.</summary>
    public const int MaxChanges = 500;

    public static readonly TimeSpan RemovedRetention = TimeSpan.FromDays(1);

    /// <summary>Cached rows without a preview (from before previews were cached) filled in per sync.</summary>
    public const int PreviewBackfill = 100;

    /// <summary>Cached rows without keywords (from before keywords were cached) filled in per sync.</summary>
    public const int KeywordBackfill = 500;

    /// <summary>Cached rows without a BIMI verdict (from before BIMI was cached) filled in per sync.</summary>
    public const int BimiBackfill = 200;

    /// <summary>How many of the newest INBOX messages are read to learn the account's authserv-id while none is known.</summary>
    public const int AuthServSample = 50;

    /// <summary>How long to wait before reading them again when they did not agree.</summary>
    public static readonly TimeSpan AuthServRetry = TimeSpan.FromHours(6);

    private static readonly ConcurrentDictionary<Guid, DateTimeOffset> AuthServTried = new();

    /// <summary>Cached rows without conversation headers filled in per sync, for accounts with conversations.</summary>
    public const int ConversationBackfill = 500;

    internal const MessageSummaryItems ListItems =
        MessageSummaryItems.UniqueId | MessageSummaryItems.Envelope | MessageSummaryItems.Flags
        | MessageSummaryItems.InternalDate | MessageSummaryItems.Size | MessageSummaryItems.BodyStructure
        | MessageSummaryItems.PreviewText | MessageSummaryItems.References;

    /// <summary><paramref name="items"/> plus the headers <see cref="BimiSenders"/> reads.</summary>
    internal static FetchRequest ListRequest(MessageSummaryItems items = ListItems) => new(items, BimiSenders.Headers);

    private const MessageFlags SystemFlags =
        MessageFlags.Seen | MessageFlags.Flagged | MessageFlags.Answered | MessageFlags.Deleted | MessageFlags.Draft;

    /// <summary>Ids per SQL statement, well below SQLite's parameter limit.</summary>
    private const int Chunk = 500;

    /// <summary>Everything a sync found on the server, applied to the database in one go.</summary>
    private sealed class SyncPlan
    {
        /// <summary>Drop all cached rows first (UIDVALIDITY changed, or the window is rebuilt).</summary>
        public bool Wipe;

        /// <summary>Rows added by paging further back are not changes: they keep the current token.</summary>
        public bool Quiet;

        public readonly List<IMessageSummary> Inserts = [];

        /// <summary>UIDs of <see cref="Inserts"/> that arrived since the last sync (not a first load or rebuild).</summary>
        public readonly HashSet<uint> Arrivals = [];

        public readonly Dictionary<uint, MessageFlags> Flags = [];

        /// <summary>Changed keywords (<see cref="Tags.Keywords.Format"/>); only for servers that keep them.</summary>
        public readonly Dictionary<uint, string> Keywords = [];

        /// <summary>Keywords for rows cached without them; only those with keywords are changes clients need to hear about.</summary>
        public readonly Dictionary<uint, string> KeywordFill = [];
        public readonly HashSet<uint> Removals = [];
        public readonly Dictionary<uint, string> Previews = [];

        /// <summary>For rows filled in with their previews: encrypted/signed and attachments, from the same structure.</summary>
        public readonly Dictionary<uint, (string Security, bool HasAttachments)> Structure = [];

        /// <summary>BIMI verdicts for rows cached without one; null means none, which no client needs to hear about.</summary>
        public readonly Dictionary<uint, BimiDto?> Bimi = [];

        /// <summary>Conversation headers for rows cached without them; clients regroup their lists.</summary>
        public readonly Dictionary<uint, ConversationHeaders> Conversations = [];

        /// <summary>Cached rows of this folder moved to another conversation (two were merged).</summary>
        public bool Merged;

        public uint? WindowStart;
        public uint? LastUid;

        /// <summary>The folder's UIDVALIDITY as the sync found it, which may be new.</summary>
        public uint? UidValidity;

        public bool ChangesRows =>
            Wipe || Inserts.Count > 0 || Flags.Count > 0 || Keywords.Count > 0 || Removals.Count > 0 || Previews.Count > 0
            || Bimi.Values.Any(b => b is not null) || KeywordFill.Values.Any(k => k != "") || Conversations.Count > 0 || Merged;
    }

    /// <summary>The cache key of a folder: its full name, with any spelling of INBOX as "INBOX".</summary>
    public static string Key(string fullName) =>
        fullName.Equals("INBOX", StringComparison.OrdinalIgnoreCase) ? "INBOX" : fullName;

    public Task<CachedFolder?> FindAsync(Guid accountId, string fullName, CancellationToken ct) =>
        db.Folders.AsNoTracking().SingleOrDefaultAsync(f => f.AccountId == accountId && f.FullName == fullName, ct);

    /// <summary>Brings the cache of <paramref name="folder"/> (just opened on <paramref name="client"/>) up to date.</summary>
    /// <param name="initialWindow">Messages to cache when the folder has no window yet.</param>
    public async Task<CachedFolder> SyncAsync(ImapClient client, MailAccount account, IMailFolder folder, int initialWindow, CancellationToken ct)
    {
        var state = await FindAsync(account.Id, Key(folder.FullName), ct);
        // Values from the SELECT/EXAMINE; changes after that are found by the next sync.
        var modSeq = client.Capabilities.Contains(ImapCapability.CondStore) ? folder.HighestModSeq : 0;
        var uidNext = folder.UidNext?.Id;
        var count = folder.Count;
        var plan = new SyncPlan { UidValidity = folder.UidValidity };

        if (state?.WindowStart is null || state.UidValidity != folder.UidValidity)
        {
            plan.Wipe = state is not null;
            await LoadNewestAsync(folder, count, uidNext, initialWindow, plan, ct);
            await LearnAuthServIdAsync(folder, null, account, plan, ct);
        }
        else
        {
            var serverKeywords = !(await tags.StorageAsync(account.Id, ct)).IsAppKept();
            await SyncWindowAsync(client, folder, state, modSeq, count, uidNext, serverKeywords, plan, ct);
            await FetchNewAsync(folder, state, count, uidNext, initialWindow, plan, ct);
            await LearnAuthServIdAsync(folder, state, account, plan, ct);
            await FillPreviewsAsync(folder, state, plan, ct);
            await FillBimiAsync(folder, account, state, plan, ct);
            await FillKeywordsAsync(folder, state, serverKeywords, plan, ct);
            if (account.Conversations)
            {
                await FillConversationsAsync(folder, state, plan, ct);
            }
        }

        // UNSEEN covers the whole folder, not just the window. Without mod-sequences there is no
        // cheap way to know whether it moved, so it is counted on every sync.
        var unread = state?.Unread;
        if (unread is null || plan.ChangesRows || modSeq == 0 || modSeq != state!.HighestModSeq || count != state.Total)
        {
            unread = await CountUnreadAsync(client, folder, ct);
        }

        return await ApplyAsync(account, Key(folder.FullName), plan, s =>
        {
            if (s.UidValidity != folder.UidValidity)
            {
                // Old UIDs mean nothing in the renumbered folder; counting starts at the next look.
                s.SeenUid = null;
            }

            s.UidValidity = folder.UidValidity;
            s.HighestModSeq = modSeq;
            s.UidNext = uidNext;
            s.Total = count;
            s.Unread = unread;
            s.SyncedAt = clock.GetUtcNow();
        }, ct);
    }

    /// <summary>
    /// Extends the window downwards so that at least <paramref name="need"/> more messages are
    /// cached (fewer if the folder has no more), and then every message as new as those (see
    /// <see cref="CoverByDateAsync"/>). Runs right after <see cref="SyncAsync"/> on the same open folder.
    /// </summary>
    public async Task<CachedFolder> ExtendAsync(MailAccount account, IMailFolder folder, CachedFolder state, int need, CancellationToken ct)
    {
        if (state.WindowStart is not { } start || start <= 1)
        {
            return state;
        }

        var older = await folder.SearchAsync(
            SearchQuery.Uids(new UniqueIdRange(new UniqueId(state.UidValidity, 1), new UniqueId(state.UidValidity, start - 1))), ct);
        var ids = older.Select(u => u.Id).Where(u => u < start).Order().ToList();
        var from = Math.Max(0, ids.Count - need);
        var fetch = ids[from..];

        var plan = new SyncPlan { Quiet = true, WindowStart = from == 0 ? 1 : fetch[0] };
        if (fetch.Count > 0)
        {
            var summaries = await folder.FetchAsync(fetch.Select(u => new UniqueId(state.UidValidity, u)).ToList(), ListRequest(), ct);
            plan.Inserts.AddRange(summaries);
            await CoverByDateAsync(folder, state.UidValidity, summaries, plan, ct);
        }

        return await ApplyAsync(account, Key(folder.FullName), plan, null, ct);
    }

    /// <summary>
    /// Newest first by date: <paramref name="take"/> rows that come after <paramref name="cursor"/>
    /// in the order of the folder lists and the unified inbox (date, account id, UID; all descending).
    /// </summary>
    public Task<List<CachedMessage>> PageByDateAsync(CachedFolder state, UnifiedCursor? cursor, int take, CancellationToken ct)
    {
        var query = db.Messages.AsNoTracking().Where(m => m.FolderId == state.Id);
        if (cursor is { } c)
        {
            // Within one folder the account is fixed, so the account part of the order is a constant.
            var account = state.AccountId.CompareTo(c.AccountId);
            query = account < 0 ? query.Where(m => m.Date <= c.Date)
                : account > 0 ? query.Where(m => m.Date < c.Date)
                : query.Where(m => m.Date < c.Date || (m.Date == c.Date && m.Uid < c.Uid));
        }

        return query.OrderByDescending(m => m.Date).ThenByDescending(m => m.Uid).Take(take).ToListAsync(ct);
    }

    public async Task<FolderChanges> ChangesAsync(CachedFolder state, long since, CancellationToken ct)
    {
        FolderChanges Result(bool reset, IReadOnlyList<MessageSummaryDto> messages, IReadOnlyList<string> removed) =>
            new(state.ChangeSeq, state.UidValidity, state.Total, state.Unread, reset, messages, removed);

        if (since < state.ResetSeq || since > state.ChangeSeq)
        {
            return Result(true, [], []);
        }

        if (since == state.ChangeSeq)
        {
            return Result(false, [], []);
        }

        var rows = await db.Messages.AsNoTracking()
            .Where(m => m.FolderId == state.Id && m.ChangeSeq > since)
            .OrderByDescending(m => m.Uid)
            .Take(MaxChanges + 1)
            .ToListAsync(ct);
        if (rows.Count > MaxChanges)
        {
            return Result(true, [], []);
        }

        var removed = await db.RemovedMessages.AsNoTracking()
            .Where(r => r.FolderId == state.Id && r.ChangeSeq > since)
            .Select(r => r.Uid)
            .ToListAsync(ct);
        return Result(false,
            rows.Select(m => ToSummaryDto(state.UidValidity, m)).ToList(),
            removed.Select(uid => MailboxIds.MessageId(state.UidValidity, uid)).ToList());
    }

    /// <summary>
    /// Cached messages of all of <paramref name="userId"/>'s accounts whose subject, names or
    /// addresses contain every term and that match <paramref name="filter"/>, newest first. Only what
    /// the cache holds is found: messages of folders the user has opened, as far back as they paged.
    /// </summary>
    /// <summary>
    /// The search over the user's cached messages, newest first: <paramref name="limit"/> hits
    /// and whether there are more. SQL narrows the rows down (dates, flags, and each clause's
    /// words anywhere in subject, names and addresses); <see cref="MailSearch.Matches"/> then
    /// checks the fields and left-out words. <paramref name="folderIds"/>: only these folders.
    /// </summary>
    public async Task<CachedSearchResult> SearchAsync(
        string userId, MailSearch search, IReadOnlyCollection<Guid>? folderIds, int limit, CancellationToken ct)
    {
        var messages = db.Messages.AsNoTracking().Where(m => m.OwnerUserId == userId);
        if (folderIds is not null)
        {
            messages = messages.Where(m => folderIds.Contains(m.FolderId));
        }

        if (search.After is { } after)
        {
            var start = MailSearch.Start(after);
            messages = messages.Where(m => m.Date >= start);
        }

        if (search.Before is { } before)
        {
            var end = MailSearch.Start(before);
            messages = messages.Where(m => m.Date < end);
        }

        messages = search.Seen switch
        {
            true => messages.Where(m => (m.Flags & MessageFlags.Seen) != 0),
            false => messages.Where(m => (m.Flags & MessageFlags.Seen) == 0),
            null => messages,
        };
        if (search.Flagged)
        {
            messages = messages.Where(m => (m.Flags & MessageFlags.Flagged) != 0);
        }

        if (search.Attachments)
        {
            messages = messages.Where(m => m.HasAttachments);
        }

        // A clause without left-out words needs one of its words somewhere in the search text.
        foreach (var clause in search.Clauses.Where(c => c.All(t => !t.Negated)))
        {
            messages = messages.Where(AnyContains(clause.Select(t => t.Text).Distinct().ToList()));
        }

        var exact = search.Clauses.All(c => c.All(t => t is { Field: SearchField.Any, Negated: false }));
        var rows = messages
            .Join(db.Folders.AsNoTracking(), m => m.FolderId, f => f.Id, (m, f) => new { Message = m, f.AccountId, f.FullName, f.UidValidity })
            .OrderByDescending(x => x.Message.Date);
        var hits = new List<SearchHit>();
        var more = false;
        // The rows are read in date order and checked here until the page is full.
        await foreach (var x in (exact ? rows.Take(limit + 1) : rows).AsAsyncEnumerable().WithCancellation(ct))
        {
            var m = x.Message;
            if (!exact && !search.Matches(m.Subject, m.From, m.To, m.Date, null, null, null))
            {
                continue;
            }

            if (hits.Count == limit)
            {
                more = true;
                break;
            }

            hits.Add(new SearchHit(x.AccountId, MailboxIds.FolderId(x.FullName), x.FullName, ToSummaryDto(x.UidValidity, m)));
        }

        return new CachedSearchResult(hits, more);
    }

    /// <summary>The cache's folder ids for these folders (account, cache key) of the user, as far as cached.</summary>
    public async Task<Dictionary<(Guid AccountId, string FullName), (Guid Id, uint UidValidity)>> FolderIdsAsync(
        IReadOnlyCollection<Guid> accountIds, CancellationToken ct) =>
        (await db.Folders.AsNoTracking().Where(f => accountIds.Contains(f.AccountId))
            .Select(f => new { f.AccountId, f.FullName, f.Id, f.UidValidity }).ToListAsync(ct))
        .ToDictionary(f => (f.AccountId, f.FullName), f => (f.Id, f.UidValidity));

    /// <summary>The cached rows of these messages (folder id, UID) as list rows, where cached.</summary>
    public async Task<Dictionary<(Guid FolderId, uint Uid), MessageSummaryDto>> SummariesAsync(
        IReadOnlyCollection<(Guid FolderId, uint UidValidity, uint Uid)> messages, CancellationToken ct)
    {
        var result = new Dictionary<(Guid, uint), MessageSummaryDto>();
        foreach (var group in messages.GroupBy(m => (m.FolderId, m.UidValidity)))
        {
            var uids = group.Select(m => m.Uid).ToList();
            var folderId = group.Key.FolderId;
            foreach (var row in await db.Messages.AsNoTracking().Where(m => m.FolderId == folderId && uids.Contains(m.Uid)).ToListAsync(ct))
            {
                result[(folderId, row.Uid)] = ToSummaryDto(group.Key.UidValidity, row);
            }
        }

        return result;
    }

    /// <summary>m => m.SearchText.Contains(a) || m.SearchText.Contains(b) || …</summary>
    private static System.Linq.Expressions.Expression<Func<CachedMessage, bool>> AnyContains(IReadOnlyList<string> words)
    {
        var m = System.Linq.Expressions.Expression.Parameter(typeof(CachedMessage), "m");
        var text = System.Linq.Expressions.Expression.Property(m, nameof(CachedMessage.SearchText));
        var contains = typeof(string).GetMethod(nameof(string.Contains), [typeof(string)])!;
        var body = words
            .Select(w => (System.Linq.Expressions.Expression)System.Linq.Expressions.Expression.Call(text, contains, System.Linq.Expressions.Expression.Constant(w)))
            .Aggregate(System.Linq.Expressions.Expression.OrElse);
        return System.Linq.Expressions.Expression.Lambda<Func<CachedMessage, bool>>(body, m);
    }

    /// <summary>
    /// The cached messages of the account in the conversation of any of <paramref name="keys"/> (a
    /// message's own id and those it references), newest first, at most <paramref name="limit"/>.
    /// </summary>
    public async Task<List<(string FullName, uint UidValidity, uint Uid)>> ConversationAsync(
        Guid accountId, IEnumerable<string> keys, int limit, CancellationToken ct)
    {
        var lookup = keys.Distinct(StringComparer.Ordinal).Take(ConversationIndex.MaxReferences + 1).ToList();
        if (lookup.Count == 0)
        {
            return [];
        }

        var ids = await db.ConversationLinks.AsNoTracking()
            .Where(l => l.AccountId == accountId && lookup.Contains(l.MessageIdHeader))
            .Select(l => (Guid?)l.ConversationId)
            .Distinct()
            .ToListAsync(ct);
        if (ids.Count == 0)
        {
            return [];
        }

        var rows = await db.Messages.AsNoTracking()
            .Where(m => ids.Contains(m.ConversationId))
            .Join(db.Folders.AsNoTracking().Where(f => f.AccountId == accountId), m => m.FolderId, f => f.Id,
                (m, f) => new { f.FullName, f.UidValidity, m.Uid, m.Date })
            .OrderByDescending(x => x.Date)
            .Take(limit)
            .ToListAsync(ct);
        return rows.Select(x => (x.FullName, x.UidValidity, x.Uid)).ToList();
    }

    /// <summary>
    /// The UIDs whose conversation the cache knows for every message of the folder (its window,
    /// once every row has its headers), so a search for the rest can skip them; null when the
    /// cache cannot be relied on and the whole folder must be searched.
    /// </summary>
    public async Task<UniqueIdRange?> ConversationsKnownAsync(Guid accountId, string fullName, uint uidValidity, CancellationToken ct)
    {
        var state = await FindAsync(accountId, fullName, ct);
        if (state is not { WindowStart: { } start } || state.UidValidity != uidValidity
            || await db.Messages.AnyAsync(m => m.FolderId == state.Id && m.MessageIdHeader == null, ct))
        {
            return null;
        }

        return state.LastUid < start ? null : new UniqueIdRange(uidValidity, start, state.LastUid);
    }

    /// <summary>Unread INBOX mail per account that arrived since the user last looked (<see cref="CachedFolder.SeenUid"/>).</summary>
    public async Task<Dictionary<Guid, int>> NewInInboxesAsync(CancellationToken ct)
    {
        var rows = await db.Folders
            .Where(f => f.FullName == "INBOX" && f.SeenUid != null)
            .Join(db.Messages, f => f.Id, m => m.FolderId, (f, m) => new { f.AccountId, f.SeenUid, m.Uid, m.Flags })
            .Where(x => x.Uid > x.SeenUid && (x.Flags & MessageFlags.Seen) == 0)
            .GroupBy(x => x.AccountId)
            .Select(g => new { AccountId = g.Key, Count = g.Count() })
            .ToListAsync(ct);
        return rows.ToDictionary(r => r.AccountId, r => r.Count);
    }

    /// <summary>The user looked at the app: what the inboxes of <paramref name="accountIds"/> hold now is no longer new.</summary>
    /// <returns>Whether any mark moved.</returns>
    public async Task<bool> MarkInboxesSeenAsync(IReadOnlyCollection<Guid> accountIds, CancellationToken ct) =>
        await db.Folders
            .Where(f => f.FullName == "INBOX" && accountIds.Contains(f.AccountId) && (f.SeenUid == null || f.SeenUid != f.LastUid))
            .ExecuteUpdateAsync(s => s.SetProperty(f => f.SeenUid, f => f.LastUid), ct) > 0;

    /// <summary>Applies a flag change the app itself just made on the server.</summary>
    public async Task ApplyFlagsAsync(Guid accountId, string fullName, uint uidValidity, IReadOnlyCollection<uint> uids,
        bool? seen, bool? flagged, CancellationToken ct)
    {
        var state = await db.Folders.SingleOrDefaultAsync(f => f.AccountId == accountId && f.FullName == fullName, ct);
        if (state is null || state.UidValidity != uidValidity)
        {
            return;
        }

        var seq = state.ChangeSeq + 1;
        var changed = 0;
        foreach (var chunk in uids.Chunk(Chunk))
        {
            var rows = await db.Messages.Where(m => m.FolderId == state.Id && chunk.Contains(m.Uid)).ToListAsync(ct);
            foreach (var row in rows)
            {
                var flags = row.Flags;
                flags = seen is { } s ? (s ? flags | MessageFlags.Seen : flags & ~MessageFlags.Seen) : flags;
                flags = flagged is { } f ? (f ? flags | MessageFlags.Flagged : flags & ~MessageFlags.Flagged) : flags;
                if (flags == row.Flags)
                {
                    continue;
                }

                if (state.Unread is { } unread && (flags & MessageFlags.Seen) != (row.Flags & MessageFlags.Seen))
                {
                    state.Unread = Math.Max(0, unread + (seen == true ? -1 : 1));
                }

                row.Flags = flags;
                row.ChangeSeq = seq;
                changed++;
            }
        }

        await tags.ApplyFlagsAsync(accountId, fullName, uidValidity, uids, seen, flagged, ct);
        if (changed > 0)
        {
            state.ChangeSeq = seq;
            await db.SaveChangesAsync(ct);
            await push.FolderChangedAsync(state.OwnerUserId, accountId, fullName);
        }
    }

    /// <summary>Applies a tag change the app itself just made: the messages' keywords as they are now.</summary>
    public async Task ApplyKeywordsAsync(Guid accountId, string fullName, uint uidValidity, IReadOnlyDictionary<uint, string> keywords, CancellationToken ct)
    {
        var state = await db.Folders.SingleOrDefaultAsync(f => f.AccountId == accountId && f.FullName == fullName, ct);
        if (state is null || state.UidValidity != uidValidity)
        {
            return;
        }

        var seq = state.ChangeSeq + 1;
        var changed = 0;
        foreach (var chunk in keywords.Keys.Chunk(Chunk))
        {
            var rows = await db.Messages.Where(m => m.FolderId == state.Id && chunk.Contains(m.Uid)).ToListAsync(ct);
            foreach (var row in rows.Where(r => r.Keywords != keywords[r.Uid]))
            {
                row.Keywords = keywords[row.Uid];
                row.ChangeSeq = seq;
                changed++;
            }
        }

        if (changed > 0)
        {
            state.ChangeSeq = seq;
            await db.SaveChangesAsync(ct);
            await push.FolderChangedAsync(state.OwnerUserId, accountId, fullName);
        }
    }

    /// <summary>Removes messages the app itself just moved or deleted.</summary>
    public async Task RemoveAsync(Guid accountId, string fullName, uint uidValidity, IReadOnlyCollection<uint> uids, CancellationToken ct)
    {
        var state = await db.Folders.SingleOrDefaultAsync(f => f.AccountId == accountId && f.FullName == fullName, ct);
        if (state is null || state.UidValidity != uidValidity)
        {
            return;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var seq = state.ChangeSeq + 1;
        var removed = await RemoveRowsAsync(state, uids, seq, ct);
        if (removed.Count > 0)
        {
            state.Total = Math.Max(0, state.Total - removed.Count);
            if (state.Unread is { } unread)
            {
                state.Unread = Math.Max(0, unread - removed.Count(r => !r.Flags.HasFlag(MessageFlags.Seen)));
            }

            state.ChangeSeq = seq;
            await db.SaveChangesAsync(ct);
        }

        await transaction.CommitAsync(ct);
        if (removed.Count > 0)
        {
            await push.FolderChangedAsync(state.OwnerUserId, accountId, fullName);
        }
    }

    /// <summary>Drops the cache of folders that no longer exist on the server (deleted or renamed).</summary>
    public async Task ForgetMissingFoldersAsync(Guid accountId, IEnumerable<string> existing, CancellationToken ct)
    {
        var names = existing.ToHashSet(StringComparer.Ordinal);
        var cached = await db.Folders.Where(f => f.AccountId == accountId).Select(f => new { f.Id, f.FullName }).ToListAsync(ct);
        var stale = cached.Where(f => !names.Contains(f.FullName)).ToList();
        if (stale.Count > 0)
        {
            var ids = stale.Select(f => f.Id).ToList();
            await db.Folders.Where(f => ids.Contains(f.Id)).ExecuteDeleteAsync(ct);
            foreach (var folder in stale)
            {
                await tags.LoseFolderAsync(accountId, folder.FullName, ct);
            }
        }
    }

    /// <summary>Drops the cache (and tag index) of a folder the app itself just deleted, with everything in it.</summary>
    public async Task ForgetFolderAsync(Guid accountId, string fullName, CancellationToken ct)
    {
        await db.Folders.Where(f => f.AccountId == accountId && f.FullName == fullName).ExecuteDeleteAsync(ct);
        await db.TaggedMessages.Where(m => m.AccountId == accountId && m.FolderName == fullName).ExecuteDeleteAsync(ct);
    }

    /// <summary>
    /// Deletes removal records older than <see cref="RemovedRetention"/>, for every user. The
    /// folder's <see cref="CachedFolder.ResetSeq"/> moves up first, so a client whose token predates
    /// a pruned removal reloads rather than keep a message that is gone.
    /// </summary>
    public async Task PruneRemovedAsync(CancellationToken ct)
    {
        var cutoff = clock.GetUtcNow() - RemovedRetention;
        var horizons = await db.RemovedMessages.IgnoreQueryFilters()
            .Where(r => r.RemovedAt < cutoff)
            .GroupBy(r => r.FolderId)
            .Select(g => new { FolderId = g.Key, Seq = g.Max(r => r.ChangeSeq) })
            .ToListAsync(ct);
        foreach (var horizon in horizons)
        {
            await db.Folders.IgnoreQueryFilters()
                .Where(f => f.Id == horizon.FolderId && f.ResetSeq < horizon.Seq)
                .ExecuteUpdateAsync(s => s.SetProperty(f => f.ResetSeq, horizon.Seq), ct);
        }

        await db.RemovedMessages.IgnoreQueryFilters().Where(r => r.RemovedAt < cutoff).ExecuteDeleteAsync(ct);
    }

    public static MessageSummaryDto ToSummaryDto(uint uidValidity, CachedMessage m) => new(
        MailboxIds.MessageId(uidValidity, m.Uid),
        m.Subject,
        m.From,
        m.To,
        m.Date,
        m.Flags.HasFlag(MessageFlags.Seen),
        m.Flags.HasFlag(MessageFlags.Flagged),
        m.Flags.HasFlag(MessageFlags.Answered),
        m.HasAttachments,
        m.Size,
        m.Preview,
        string.IsNullOrEmpty(m.BimiDomain) ? null : new BimiDto(m.BimiDomain, m.BimiSelector),
        Keywords.ForClient(m.Keywords),
        m.ConversationId,
        Crypto.SecurityParts.ForClient(m.Security),
        string.IsNullOrEmpty(m.MessageIdHeader) ? null : m.MessageIdHeader);

    /// <summary>At most this many messages of a conversation in one folder are summed up for its row.</summary>
    public const int MaxMembers = 200;

    /// <summary>
    /// The cached messages of a conversation in one folder, newest first, and whether the user
    /// answered in it: a message of the conversation marked answered, or one in Sent (any folder).
    /// </summary>
    /// <param name="sentFullName">The account's Sent folder (cache key); null when unknown.</param>
    public async Task<ConversationMembersDto?> MembersAsync(
        Guid accountId, string folderId, Guid conversationId, string? sentFullName, CancellationToken ct)
    {
        if (MailboxIds.FolderFullName(folderId) is not { } fullName || await FindAsync(accountId, Key(fullName), ct) is not { } state)
        {
            return null;
        }

        var rows = await db.Messages.AsNoTracking()
            .Where(m => m.FolderId == state.Id && m.ConversationId == conversationId)
            .OrderByDescending(m => m.Date)
            .Take(MaxMembers)
            .Select(m => new { m.Uid, m.Flags, m.HasAttachments, m.From, m.Date })
            .ToListAsync(ct);
        var replied = rows.Any(r => r.Flags.HasFlag(MessageFlags.Answered))
            || await db.Messages.AsNoTracking()
                .Where(m => m.ConversationId == conversationId)
                .Join(db.Folders.AsNoTracking().Where(f => f.AccountId == accountId), m => m.FolderId, f => f.Id, (m, f) => new { m.Flags, f.FullName })
                .AnyAsync(x => x.FullName == sentFullName || (x.Flags & MessageFlags.Answered) != 0, ct);
        return new ConversationMembersDto(accountId, folderId, conversationId,
            rows.Select(r => new ConversationMemberDto(
                MailboxIds.MessageId(state.UidValidity, r.Uid),
                r.Flags.HasFlag(MessageFlags.Seen),
                r.Flags.HasFlag(MessageFlags.Flagged),
                r.Flags.HasFlag(MessageFlags.Answered),
                r.HasAttachments,
                r.From,
                r.Date)).ToList(),
            replied);
    }

    /// <summary>The conversation of each of these messages that the cache knows, by UID.</summary>
    public async Task<Dictionary<uint, Guid>> ConversationIdsAsync(Guid accountId, string fullName, uint uidValidity, IReadOnlyCollection<uint> uids, CancellationToken ct)
    {
        var state = await FindAsync(accountId, fullName, ct);
        if (state is null || state.UidValidity != uidValidity || uids.Count == 0)
        {
            return [];
        }

        var found = new Dictionary<uint, Guid>();
        foreach (var chunk in uids.Chunk(Chunk))
        {
            var rows = await db.Messages.AsNoTracking()
                .Where(m => m.FolderId == state.Id && chunk.Contains(m.Uid) && m.ConversationId != null)
                .Select(m => new { m.Uid, m.ConversationId })
                .ToListAsync(ct);
            foreach (var row in rows)
            {
                found[row.Uid] = row.ConversationId!.Value;
            }
        }

        return found;
    }

    private static async Task LoadNewestAsync(IMailFolder folder, int count, uint? uidNext, int window, SyncPlan plan, CancellationToken ct)
    {
        var first = Math.Max(0, count - window);
        var summaries = count == 0 ? [] : await folder.FetchAsync(first, count - 1, ListRequest(), ct);
        plan.Inserts.AddRange(summaries);
        plan.WindowStart = first == 0 || summaries.Count == 0 ? 1 : summaries.Min(s => s.UniqueId.Id);
        plan.LastUid = Math.Max(summaries.Count == 0 ? 0 : summaries.Max(s => s.UniqueId.Id), (uidNext ?? 1) - 1);
        await CoverByDateAsync(folder, folder.UidValidity, summaries, plan, ct);
    }

    /// <summary>
    /// Lists are ordered by date, but the window is a range of UIDs, and UIDs need not follow dates
    /// (a Gmail label numbers its messages in the order they were labelled; mail moved or imported
    /// into a folder gets new UIDs). So that the window holds every message at least as new as the
    /// oldest of <paramref name="loaded"/>, it is extended down to the lowest UID below it that was
    /// sent since then (a day early: SENTSINCE compares dates without time or zone), by at most
    /// <see cref="MaxNewMessages"/> messages.
    /// </summary>
    private static async Task CoverByDateAsync(IMailFolder folder, uint uidValidity, IList<IMessageSummary> loaded, SyncPlan plan, CancellationToken ct)
    {
        if (plan.WindowStart is not { } start || start <= 1 || loaded.Count == 0)
        {
            return;
        }

        var oldest = loaded.Min(s => s.Envelope?.Date ?? s.InternalDate ?? DateTimeOffset.UnixEpoch);
        var below = new UniqueIdRange(new UniqueId(uidValidity, 1), new UniqueId(uidValidity, start - 1));
        var newer = await folder.SearchAsync(SearchQuery.Uids(below).And(SearchQuery.SentSince(oldest.UtcDateTime.Date.AddDays(-1))), ct);
        var lowest = newer.Select(u => u.Id).Where(u => u < start).DefaultIfEmpty(start).Min();
        if (lowest >= start)
        {
            return;
        }

        // The window must stay contiguous: everything between the lowest such message and the window comes along.
        var between = await folder.SearchAsync(SearchQuery.Uids(new UniqueIdRange(new UniqueId(uidValidity, lowest), new UniqueId(uidValidity, start - 1))), ct);
        var fetch = between.Select(u => u.Id).Where(u => u >= lowest && u < start).Order().TakeLast(MaxNewMessages).ToList();
        if (fetch.Count == 0)
        {
            return;
        }

        plan.Inserts.AddRange(await folder.FetchAsync(fetch.Select(u => new UniqueId(uidValidity, u)).ToList(), ListRequest(), ct));
        plan.WindowStart = fetch[0];
    }

    /// <summary>Flag changes and removals inside the cached window.</summary>
    /// <param name="serverKeywords">Compare keywords too; not for accounts whose tags the app keeps itself.</param>
    private async Task SyncWindowAsync(ImapClient client, IMailFolder folder, CachedFolder state, ulong modSeq, int count, uint? uidNext,
        bool serverKeywords, SyncPlan plan, CancellationToken ct)
    {
        var cached = await db.Messages.AsNoTracking()
            .Where(m => m.FolderId == state.Id)
            .Select(m => new { m.Uid, m.Flags, m.Keywords })
            .ToDictionaryAsync(m => m.Uid, m => (m.Flags, m.Keywords), ct);
        if (cached.Count == 0)
        {
            return;
        }

        var range = new UniqueIdRange(state.UidValidity, state.WindowStart!.Value, Math.Max(state.WindowStart.Value, state.LastUid));
        var condStore = modSeq > 0 && state.HighestModSeq > 0;
        IList<IMessageSummary> changed;
        HashSet<uint>? present = null;
        List<UniqueId> vanished = [];

        if (condStore && client.Capabilities.Contains(ImapCapability.QuickResync))
        {
            if (modSeq == state.HighestModSeq)
            {
                return;
            }

            void OnVanished(object? sender, MessagesVanishedEventArgs e) => vanished.AddRange(e.UniqueIds);
            folder.MessagesVanished += OnVanished;
            try
            {
                changed = await folder.FetchAsync(range, ChangedSince(state.HighestModSeq), ct);
            }
            finally
            {
                folder.MessagesVanished -= OnVanished;
            }
        }
        else if (condStore)
        {
            changed = modSeq == state.HighestModSeq ? [] : await folder.FetchAsync(range, ChangedSince(state.HighestModSeq), ct);
            // Without an added or removed message, neither the count nor UIDNEXT moves.
            if (count != state.Total || uidNext is null || uidNext != state.UidNext)
            {
                present = (await folder.SearchAsync(SearchQuery.Uids(range), ct)).Select(u => u.Id).ToHashSet();
            }
        }
        else
        {
            changed = await folder.FetchAsync(range, MessageSummaryItems.UniqueId | MessageSummaryItems.Flags, ct);
            present = changed.Select(s => s.UniqueId.Id).ToHashSet();
        }

        foreach (var summary in changed)
        {
            if (summary.Flags is not { } flags || !cached.TryGetValue(summary.UniqueId.Id, out var old))
            {
                continue;
            }

            if ((flags & SystemFlags) != old.Flags)
            {
                plan.Flags[summary.UniqueId.Id] = flags & SystemFlags;
            }

            if (serverKeywords && old.Keywords is not null && Keywords.Format(summary.Keywords) is var keywords && keywords != old.Keywords)
            {
                plan.Keywords[summary.UniqueId.Id] = keywords;
            }
        }

        foreach (var uid in vanished)
        {
            if (cached.ContainsKey(uid.Id))
            {
                plan.Removals.Add(uid.Id);
                plan.Flags.Remove(uid.Id);
                plan.Keywords.Remove(uid.Id);
            }
        }

        if (present is not null)
        {
            foreach (var uid in cached.Keys.Where(u => !present.Contains(u)))
            {
                plan.Removals.Add(uid);
                plan.Flags.Remove(uid);
                plan.Keywords.Remove(uid);
            }
        }
    }

    /// <summary>Messages above <see cref="CachedFolder.LastUid"/>.</summary>
    private async Task FetchNewAsync(IMailFolder folder, CachedFolder state, int count, uint? uidNext, int window, SyncPlan plan, CancellationToken ct)
    {
        if (uidNext is { } next && next - 1 <= state.LastUid)
        {
            return;
        }

        // "n:*" always includes the highest UID, even when it is below n; filter those out.
        var found = await folder.SearchAsync(
            SearchQuery.Uids(new UniqueIdRange(new UniqueId(state.UidValidity, state.LastUid + 1), UniqueId.MaxValue)), ct);
        var fresh = found.Where(u => u.Id > state.LastUid).ToList();
        if (fresh.Count > MaxNewMessages)
        {
            logger.LogInformation("{Count} new messages in a cached folder; rebuilding its window", fresh.Count);
            plan.Wipe = true;
            plan.Flags.Clear();
            plan.Keywords.Clear();
            plan.Removals.Clear();
            await LoadNewestAsync(folder, count, uidNext, window, plan, ct);
            return;
        }

        if (fresh.Count > 0)
        {
            plan.Inserts.AddRange(await folder.FetchAsync(fresh, ListRequest(), ct));
            plan.Arrivals.UnionWith(fresh.Select(u => u.Id));
        }

        plan.LastUid = Math.Max(state.LastUid, Math.Max(fresh.Count == 0 ? 0 : fresh.Max(u => u.Id), (uidNext ?? 1) - 1));
    }

    /// <summary>
    /// Learns or updates the account's <see cref="MailAccount.AuthServId"/> from INBOX messages:
    /// the ones this sync brings, or, while none is known and they are too few, the newest cached
    /// ones (<see cref="AuthServSample"/>, at most every <see cref="AuthServRetry"/>, since a server
    /// that stamps nothing never gives an answer). A change makes every BIMI verdict of the account
    /// be made again (<see cref="FillBimiAsync"/>).
    /// </summary>
    private async Task LearnAuthServIdAsync(IMailFolder folder, CachedFolder? state, MailAccount account, SyncPlan plan, CancellationToken ct)
    {
        if (!MailboxService.IsInbox(folder.FullName))
        {
            return;
        }

        var learnt = AuthServIds.Learn(plan.Inserts.Select(s => s.Headers), account.AuthServId);
        var now = clock.GetUtcNow();
        if (learnt is null && state is not null
            && (!AuthServTried.TryGetValue(account.Id, out var tried) || now - tried > AuthServRetry))
        {
            AuthServTried[account.Id] = now;
            var uids = await db.Messages.AsNoTracking()
                .Where(m => m.FolderId == state.Id)
                .OrderByDescending(m => m.Uid)
                .Select(m => m.Uid)
                .Take(AuthServSample)
                .ToListAsync(ct);
            if (uids.Count > 0)
            {
                var sample = await folder.FetchAsync(uids.Select(u => new UniqueId(state.UidValidity, u)).ToList(), ListRequest(MessageSummaryItems.UniqueId), ct);
                learnt = AuthServIds.Learn(sample.Select(s => s.Headers), null);
            }
        }

        if (learnt == account.AuthServId)
        {
            return;
        }

        account.AuthServId = learnt;
        await db.Accounts.Where(a => a.Id == account.Id).ExecuteUpdateAsync(u => u.SetProperty(a => a.AuthServId, learnt), ct);
        await db.Messages.Where(m => db.Folders.Any(f => f.Id == m.FolderId && f.AccountId == account.Id))
            .ExecuteUpdateAsync(u => u.SetProperty(m => m.BimiDomain, (string?)null), ct);
        logger.LogInformation("Learnt which server stamps the mail of account {AccountId}", account.Id);
    }

    /// <summary>Previews for rows cached without one, newest first, <see cref="PreviewBackfill"/> per sync.</summary>
    private async Task FillPreviewsAsync(IMailFolder folder, CachedFolder state, SyncPlan plan, CancellationToken ct)
    {
        if (plan.Wipe)
        {
            return;
        }

        var missing = await db.Messages.AsNoTracking()
            .Where(m => m.FolderId == state.Id && (m.Preview == null || m.Security == null))
            .OrderByDescending(m => m.Uid)
            .Select(m => m.Uid)
            .Take(PreviewBackfill)
            .ToListAsync(ct);
        missing.RemoveAll(plan.Removals.Contains);
        if (missing.Count == 0)
        {
            return;
        }

        var summaries = await folder.FetchAsync(
            missing.Select(u => new UniqueId(state.UidValidity, u)).ToList(),
            MessageSummaryItems.UniqueId | MessageSummaryItems.BodyStructure | MessageSummaryItems.PreviewText, ct);
        foreach (var summary in summaries)
        {
            plan.Previews[summary.UniqueId.Id] = MessagePreview.Normalize(summary.PreviewText);
            plan.Structure[summary.UniqueId.Id] = (Crypto.SecurityParts.Kind(summary), Crypto.SecurityParts.HasAttachments(summary));
        }
    }

    /// <summary>BIMI verdicts for rows cached without one, newest first, <see cref="BimiBackfill"/> per sync.</summary>
    private async Task FillBimiAsync(IMailFolder folder, MailAccount account, CachedFolder state, SyncPlan plan, CancellationToken ct)
    {
        if (plan.Wipe)
        {
            return;
        }

        var missing = await db.Messages.AsNoTracking()
            .Where(m => m.FolderId == state.Id && m.BimiDomain == null)
            .OrderByDescending(m => m.Uid)
            .Select(m => m.Uid)
            .Take(BimiBackfill)
            .ToListAsync(ct);
        missing.RemoveAll(plan.Removals.Contains);
        if (missing.Count == 0)
        {
            return;
        }

        var summaries = await folder.FetchAsync(
            missing.Select(u => new UniqueId(state.UidValidity, u)).ToList(),
            ListRequest(MessageSummaryItems.UniqueId | MessageSummaryItems.Envelope), ct);
        foreach (var summary in summaries)
        {
            plan.Bimi[summary.UniqueId.Id] = bimi.Find(account, summary);
        }
    }

    /// <summary>Keywords for rows cached without them, newest first, <see cref="KeywordBackfill"/> per sync.</summary>
    private async Task FillKeywordsAsync(IMailFolder folder, CachedFolder state, bool serverKeywords, SyncPlan plan, CancellationToken ct)
    {
        if (plan.Wipe)
        {
            return;
        }

        var missing = await db.Messages.AsNoTracking()
            .Where(m => m.FolderId == state.Id && m.Keywords == null)
            .OrderByDescending(m => m.Uid)
            .Select(m => m.Uid)
            .Take(KeywordBackfill)
            .ToListAsync(ct);
        missing.RemoveAll(plan.Removals.Contains);
        if (missing.Count == 0)
        {
            return;
        }

        if (!serverKeywords)
        {
            // Rows cached before the account's tags were kept by the app: they have none yet.
            missing.ForEach(uid => plan.KeywordFill[uid] = "");
            return;
        }

        var summaries = await folder.FetchAsync(
            missing.Select(u => new UniqueId(state.UidValidity, u)).ToList(), MessageSummaryItems.UniqueId | MessageSummaryItems.Flags, ct);
        foreach (var summary in summaries)
        {
            plan.KeywordFill[summary.UniqueId.Id] = Keywords.Format(summary.Keywords);
        }
    }

    /// <summary>Conversation headers for rows cached without them, newest first, <see cref="ConversationBackfill"/> per sync.</summary>
    private async Task FillConversationsAsync(IMailFolder folder, CachedFolder state, SyncPlan plan, CancellationToken ct)
    {
        if (plan.Wipe)
        {
            return;
        }

        var missing = await db.Messages.AsNoTracking()
            .Where(m => m.FolderId == state.Id && m.MessageIdHeader == null)
            .OrderByDescending(m => m.Uid)
            .Select(m => m.Uid)
            .Take(ConversationBackfill)
            .ToListAsync(ct);
        missing.RemoveAll(plan.Removals.Contains);
        if (missing.Count == 0)
        {
            return;
        }

        var summaries = await folder.FetchAsync(
            missing.Select(u => new UniqueId(state.UidValidity, u)).ToList(),
            MessageSummaryItems.UniqueId | MessageSummaryItems.Envelope | MessageSummaryItems.References, ct);
        foreach (var summary in summaries)
        {
            plan.Conversations[summary.UniqueId.Id] = ConversationHeaders.Of(summary);
        }
    }

    private static FetchRequest ChangedSince(ulong modSeq) =>
        new(MessageSummaryItems.UniqueId | MessageSummaryItems.Flags | MessageSummaryItems.ModSeq) { ChangedSince = modSeq };

    private static async Task<int> CountUnreadAsync(ImapClient client, IMailFolder folder, CancellationToken ct) =>
        client.Capabilities.Contains(ImapCapability.ESearch)
            ? (await folder.SearchAsync(SearchOptions.Count, SearchQuery.NotSeen, ct)).Count
            : (await folder.SearchAsync(SearchQuery.NotSeen, ct)).Count;

    private async Task<CachedFolder> ApplyAsync(MailAccount account, string fullName, SyncPlan plan, Action<CachedFolder>? update, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var state = await db.Folders.SingleOrDefaultAsync(f => f.AccountId == account.Id && f.FullName == fullName, ct);
        if (state is null)
        {
            state = new CachedFolder
            {
                Id = Guid.CreateVersion7(),
                AccountId = account.Id,
                OwnerUserId = account.OwnerUserId,
                FullName = fullName,
            };
            db.Folders.Add(state);
        }

        var seq = plan.Quiet ? state.ChangeSeq : state.ChangeSeq + 1;
        var (total, unread) = (state.Total, state.Unread);
        if (plan.Wipe)
        {
            await db.Messages.Where(m => m.FolderId == state.Id).ExecuteDeleteAsync(ct);
            await db.RemovedMessages.Where(r => r.FolderId == state.Id).ExecuteDeleteAsync(ct);
            // Clients holding an older token cannot be told what the wipe removed: they reload.
            state.ResetSeq = seq;
        }

        await RemoveRowsAsync(state, plan.Removals, seq, ct);

        foreach (var group in plan.Flags.GroupBy(f => f.Value, f => f.Key))
        {
            foreach (var chunk in group.Chunk(Chunk))
            {
                await db.Messages
                    .Where(m => m.FolderId == state.Id && chunk.Contains(m.Uid))
                    .ExecuteUpdateAsync(s => s.SetProperty(m => m.Flags, group.Key).SetProperty(m => m.ChangeSeq, seq), ct);
            }
        }

        foreach (var group in plan.Keywords.GroupBy(k => k.Value, k => k.Key))
        {
            foreach (var chunk in group.Chunk(Chunk))
            {
                await db.Messages
                    .Where(m => m.FolderId == state.Id && chunk.Contains(m.Uid))
                    .ExecuteUpdateAsync(s => s.SetProperty(m => m.Keywords, group.Key).SetProperty(m => m.ChangeSeq, seq), ct);
            }
        }

        foreach (var group in plan.KeywordFill.GroupBy(k => k.Value, k => k.Key))
        {
            foreach (var chunk in group.Chunk(Chunk))
            {
                var rows = db.Messages.Where(m => m.FolderId == state.Id && chunk.Contains(m.Uid));
                await (group.Key == ""
                    ? rows.ExecuteUpdateAsync(s => s.SetProperty(m => m.Keywords, ""), ct)
                    : rows.ExecuteUpdateAsync(s => s.SetProperty(m => m.Keywords, group.Key).SetProperty(m => m.ChangeSeq, seq), ct));
            }
        }

        foreach (var (uid, preview) in plan.Previews)
        {
            var rows = db.Messages.Where(m => m.FolderId == state.Id && m.Uid == uid);
            await (plan.Structure.TryGetValue(uid, out var structure)
                ? rows.ExecuteUpdateAsync(s => s
                    .SetProperty(m => m.Preview, preview)
                    .SetProperty(m => m.Security, structure.Security)
                    .SetProperty(m => m.HasAttachments, structure.HasAttachments)
                    .SetProperty(m => m.ChangeSeq, seq), ct)
                : rows.ExecuteUpdateAsync(s => s.SetProperty(m => m.Preview, preview).SetProperty(m => m.ChangeSeq, seq), ct));
        }

        foreach (var (uid, sender) in plan.Bimi)
        {
            var rows = db.Messages.Where(m => m.FolderId == state.Id && m.Uid == uid);
            await (sender is null
                ? rows.ExecuteUpdateAsync(s => s.SetProperty(m => m.BimiDomain, ""), ct)
                : rows.ExecuteUpdateAsync(s => s
                    .SetProperty(m => m.BimiDomain, sender.Domain)
                    .SetProperty(m => m.BimiSelector, sender.Selector)
                    .SetProperty(m => m.ChangeSeq, seq), ct));
        }

        var inserts = plan.Inserts.DistinctBy(s => s.UniqueId.Id).ToList();
        foreach (var chunk in inserts.Select(s => s.UniqueId.Id).Chunk(Chunk))
        {
            await db.Messages.Where(m => m.FolderId == state.Id && chunk.Contains(m.Uid)).ExecuteDeleteAsync(ct);
        }

        var localKeywords = await tags.ClaimAsync(account.Id, fullName, plan.UidValidity ?? state.UidValidity, inserts, ct);
        var headers = inserts.Select(ConversationHeaders.Of).ToList();
        var fills = plan.Conversations.ToList();
        var assignment = await conversations.AssignAsync(account.Id, account.OwnerUserId, [.. headers, .. fills.Select(f => f.Value)], state.Id, seq, ct);
        var conversationIds = assignment.Ids;
        plan.Merged = assignment.ChangedHere;
        var added = inserts.Select((s, i) =>
            ToCachedMessage(state, s, bimi.Find(account, s), localKeywords.GetValueOrDefault(s.UniqueId.Id), headers[i], conversationIds[i], seq)).ToList();
        db.Messages.AddRange(added);
        foreach (var ((uid, filled), i) in fills.Select((f, i) => (f, i)))
        {
            var conversationId = conversationIds[headers.Count + i];
            await db.Messages
                .Where(m => m.FolderId == state.Id && m.Uid == uid)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(m => m.MessageIdHeader, filled.MessageId)
                    .SetProperty(m => m.ParentIdHeader, filled.ParentId)
                    .SetProperty(m => m.ConversationId, conversationId)
                    .SetProperty(m => m.ChangeSeq, seq), ct);
        }

        if (plan.WindowStart is { } windowStart)
        {
            state.WindowStart = windowStart;
        }

        if (plan.LastUid is { } lastUid)
        {
            state.LastUid = lastUid;
        }

        update?.Invoke(state);
        if (plan.ChangesRows)
        {
            state.ChangeSeq = seq;
        }

        if (plan.Wipe)
        {
            // A new UIDVALIDITY renumbered the folder: the index's places in it are gone.
            await tags.LoseAsync(account.Id, fullName, state.UidValidity, null, ct);
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // The account was deleted while its folder was being synced: its rows' foreign key fails.
            if (await db.Accounts.IgnoreQueryFilters().AnyAsync(a => a.Id == account.Id, ct))
            {
                throw;
            }

            throw new MailboxNotFoundException("The account");
        }

        await tags.FollowCacheAsync(account.Id, state,
            inserts.Select(s => s.UniqueId.Id).Concat(plan.Flags.Keys).Concat(plan.Keywords.Keys).Concat(plan.Previews.Keys)
                .Concat(plan.KeywordFill.Where(k => k.Value != "").Select(k => k.Key)).ToList(), ct);
        await transaction.CommitAsync(ct);
        // Rows added by paging further back change no client's list.
        if (!plan.Quiet && (plan.ChangesRows || state.Total != total || state.Unread != unread))
        {
            await push.FolderChangedAsync(state.OwnerUserId, account.Id, fullName);
        }

        foreach (var other in assignment.ChangedFolders)
        {
            await push.FolderChangedAsync(other.OwnerUserId, account.Id, other.FullName);
        }

        // Rules ran before this sync, so what is left in the INBOX stays there. Mail that arrives
        // already read (moved in, or read elsewhere first) is not news.
        if (fullName == "INBOX" && account.Notifications && !plan.Wipe)
        {
            var arrived = added.Where(m => plan.Arrivals.Contains(m.Uid) && !m.Flags.HasFlag(MessageFlags.Seen)).ToList();
            if (arrived.Count > 0)
            {
                await push.NewMailAsync(state.OwnerUserId, account.Id, fullName, state.UidValidity, arrived);
            }
        }

        return state;
    }

    /// <summary>Deletes rows and records the removals for polling clients; returns the rows that existed.</summary>
    private async Task<List<CachedMessage>> RemoveRowsAsync(CachedFolder state, IReadOnlyCollection<uint> uids, long seq, CancellationToken ct)
    {
        var removed = new List<CachedMessage>();
        var now = clock.GetUtcNow();
        foreach (var chunk in uids.Chunk(Chunk))
        {
            var rows = await db.Messages.AsNoTracking().Where(m => m.FolderId == state.Id && chunk.Contains(m.Uid)).ToListAsync(ct);
            if (rows.Count == 0)
            {
                continue;
            }

            await db.Messages.Where(m => m.FolderId == state.Id && chunk.Contains(m.Uid)).ExecuteDeleteAsync(ct);
            db.RemovedMessages.AddRange(rows.Select(r => new RemovedMessage
            {
                FolderId = state.Id,
                Uid = r.Uid,
                OwnerUserId = state.OwnerUserId,
                ChangeSeq = seq,
                RemovedAt = now,
            }));
            removed.AddRange(rows);
        }

        await tags.LoseAsync(state.AccountId, state.FullName, state.UidValidity, uids, ct);
        return removed;
    }

    /// <param name="localKeywords">The tag index's keywords, for an account whose server keeps none; null takes the server's.</param>
    private static CachedMessage ToCachedMessage(
        CachedFolder state, IMessageSummary s, BimiDto? sender, string? localKeywords, ConversationHeaders headers, Guid conversationId, long seq)
    {
        var subject = s.Envelope?.Subject ?? "";
        var from = AddressDto.From(s.Envelope?.From);
        var to = AddressDto.From(s.Envelope?.To);
        return new CachedMessage
        {
            FolderId = state.Id,
            Uid = s.UniqueId.Id,
            OwnerUserId = state.OwnerUserId,
            Subject = subject,
            From = from,
            To = to,
            SearchText = SearchText(subject, from.Concat(to)),
            Date = s.Envelope?.Date ?? s.InternalDate ?? DateTimeOffset.UnixEpoch,
            HasAttachments = Crypto.SecurityParts.HasAttachments(s),
            Security = Crypto.SecurityParts.Kind(s),
            Size = (long)(s.Size ?? 0),
            Preview = MessagePreview.Normalize(s.PreviewText),
            BimiDomain = sender?.Domain ?? "",
            BimiSelector = sender?.Selector,
            Flags = (s.Flags ?? MessageFlags.None) & SystemFlags,
            Keywords = localKeywords ?? Keywords.Format(s.Keywords),
            MessageIdHeader = headers.MessageId,
            ParentIdHeader = headers.ParentId,
            ConversationId = conversationId,
            ChangeSeq = seq,
        };
    }

    private static string SearchText(string subject, IEnumerable<AddressDto> addresses)
    {
        var text = SearchTerms.Normalize(string.Join('\n', addresses.Select(a => $"{a.Name} {a.Address}").Prepend(subject)));
        return text.Length > 4000 ? text[..4000] : text;
    }
}
