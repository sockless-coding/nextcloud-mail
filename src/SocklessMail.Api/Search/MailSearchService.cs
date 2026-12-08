using Microsoft.EntityFrameworkCore;
using SocklessMail.Api.Accounts;
using SocklessMail.Api.Data;
using SocklessMail.Api.Mailbox;
using SocklessMail.Api.Sync;

namespace SocklessMail.Api.Search;

/// <summary>
/// The search across all accounts: the search index (message text) for the folders it covers,
/// and the header cache (subject, names, addresses) for everything. A cache hit in an indexed
/// folder counts only when the index does not have the message (yet): new mail since the last
/// pass, or mail the first fill has not reached. Otherwise the index decides, as it also knows
/// the text (a left-out word in the text, say). Hits come newest first; where the cache has the
/// message, its row is shown (it has the sender logo, tags and conversation).
/// </summary>
public sealed class MailSearchService(
    AccountService accounts, MailboxService mailbox, FolderCache cache, SearchIndexStore store,
    AppSettings appSettings, MailDbContext db, ILogger<MailSearchService> logger)
{
    public async Task<AllSearchResult> SearchAsync(string userId, MailSearch search, int limit, CancellationToken ct)
    {
        var list = await accounts.ListAsync(userId, ct);
        var ids = list.Select(a => a.Id).ToList();
        var cacheFolders = await cache.FolderIdsAsync(ids, ct);

        // in:sent and the like: each account's folder of that use.
        Dictionary<Guid, string>? roleFolder = null;
        if (search.In is { } role)
        {
            roleFolder = [];
            foreach (var account in list)
            {
                try
                {
                    var folderId = role == "inbox" ? MailboxIds.FolderId("INBOX") : (await mailbox.FolderRolesAsync(account, ct)).GetValueOrDefault(role);
                    if (folderId is not null && MailboxIds.FolderFullName(folderId) is { } fullName)
                    {
                        roleFolder[account.Id] = FolderCache.Key(fullName);
                    }
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    // An account that cannot be reached just has no hits.
                    logger.LogInformation(e, "Search: no folder roles for account {AccountId}", account.Id);
                }
            }
        }

        // The index's folders per account, and those it answers for alone.
        var admin = await appSettings.GetAsync(ct);
        var own = await db.AccountIndexSettings.AsNoTracking().Where(s => ids.Contains(s.AccountId)).ToDictionaryAsync(s => s.AccountId, ct);
        var indexFolders = new Dictionary<Guid, IReadOnlyCollection<string>>();
        if (admin.SearchIndex)
        {
            foreach (var account in list.Where(a => IndexSettings.Effective(admin, own.GetValueOrDefault(a.Id)).Enabled))
            {
                var folders = await store.FoldersAsync(account.Id, ct);
                if (roleFolder is not null)
                {
                    folders = roleFolder.TryGetValue(account.Id, out var only) ? folders.Where(f => f == only).ToList() : [];
                }

                if (folders.Count == 0)
                {
                    continue;
                }

                indexFolders[account.Id] = folders;
            }
        }

        var indexed = indexFolders.Count > 0
            ? await store.SearchAsync(userId, search, indexFolders, limit, ct)
            : ([], false);

        List<Guid>? cacheOnly = roleFolder is null ? null
            : roleFolder.Select(r => cacheFolders.TryGetValue((r.Key, r.Value), out var c) ? c.Id : Guid.Empty).Where(g => g != Guid.Empty).ToList();
        var cached = cacheOnly is { Count: 0 }
            ? new CachedSearchResult([], false)
            : await cache.SearchAsync(userId, search, cacheOnly, limit, ct);

        // The cache's rows where it has them: sender logos, tags, conversations, current flags.
        var lookup = indexed.Item1
            .Select(h => cacheFolders.TryGetValue((h.AccountId, h.Folder), out var c) && c.UidValidity == h.UidValidity
                && MailboxIds.TryParseMessageId(h.Message.Id, out _, out var uid) ? (c.Id, h.UidValidity, uid) : default)
            .Where(x => x.Id != Guid.Empty)
            .ToList();
        var rows = lookup.Count == 0 ? [] : await cache.SummariesAsync(lookup, ct);
        var hits = indexed.Item1.Select(h =>
        {
            var message = cacheFolders.TryGetValue((h.AccountId, h.Folder), out var c) && MailboxIds.TryParseMessageId(h.Message.Id, out _, out var uid)
                && rows.TryGetValue((c.Id, uid), out var row) ? row : h.Message;
            return new SearchHit(h.AccountId, MailboxIds.FolderId(h.Folder), h.Folder, message);
        }).ToList();

        var seen = hits.Select(Key).ToHashSet(StringComparer.Ordinal);
        var known = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in cached.Hits.Where(h => indexFolders.TryGetValue(h.AccountId, out var f) && f.Contains(h.FolderFullName))
                     .GroupBy(h => (h.AccountId, h.FolderFullName)))
        {
            var byUid = group.Select(h => MailboxIds.TryParseMessageId(h.Message.Id, out var v, out var uid) ? (v, uid, h) : default).Where(x => x.h is not null).ToList();
            foreach (var validity in byUid.GroupBy(x => x.v))
            {
                var indexedUids = await store.IndexedUidsAsync(group.Key.AccountId, group.Key.FolderFullName, validity.Key, validity.Select(x => x.uid).ToList(), ct);
                known.UnionWith(validity.Where(x => indexedUids.Contains(x.uid)).Select(x => Key(x.h)));
            }
        }

        hits.AddRange(cached.Hits.Where(h => !known.Contains(Key(h)) && seen.Add(Key(h))));
        var merged = hits.OrderByDescending(h => h.Message.Date).ToList();
        return new AllSearchResult(merged.Take(limit).ToList(), indexed.Item2 || cached.More || merged.Count > limit, indexFolders.Count > 0);
    }

    private static string Key(SearchHit hit) => $"{hit.AccountId:N}/{hit.FolderFullName}/{hit.Message.Id}";
}
