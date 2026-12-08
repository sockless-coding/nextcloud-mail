using SocklessMail.Api.Data;
using SocklessMail.Api.Mailbox;
using SocklessMail.Api.Search;

namespace SocklessMail.Tests;

public sealed class SearchIndexTests : IDisposable
{
    private static readonly Guid Account = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Other = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"sockless-index-{Guid.NewGuid():N}.db");
    private readonly SearchIndexStore _store;

    private CancellationToken Ct => TestContext.Current.CancellationToken;

    public SearchIndexTests() => _store = new SearchIndexStore(_path);

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var file in new[] { _path, _path + "-wal", _path + "-shm" }.Where(File.Exists))
        {
            File.Delete(file);
        }
    }

    private static IndexedMessage Message(uint uid, string subject, string body, string from = "Bob Builder <bob@example.test>",
        string folder = "INBOX", Guid? account = null, string owner = "alice", int daysAgo = 1, bool seen = true)
    {
        var name = from.Split('<')[0].Trim();
        var address = from.Split('<', '>')[1];
        return new IndexedMessage(owner, account ?? Account, folder, 7, uid, DateTimeOffset.UtcNow.AddDays(-daysAgo), seen, false, false, false, 100, false,
            subject, [new AddressDto(name, address)], [new AddressDto("Alice", "alice@example.test")], body[..Math.Min(20, body.Length)], null, body);
    }

    private async Task<string[]> Search(string query, string owner = "alice", IReadOnlyDictionary<Guid, IReadOnlyCollection<string>>? folders = null)
    {
        var (hits, _) = await _store.SearchAsync(owner, SearchTerms.Parse(query),
            folders ?? new Dictionary<Guid, IReadOnlyCollection<string>> { [Account] = ["INBOX", "Sent"], [Other] = ["INBOX"] }, 50, Ct);
        return hits.Select(h => h.Message.Subject).ToArray();
    }

    [Fact]
    public async Task Message_text_is_searched_by_words_and_their_beginnings()
    {
        await _store.FolderAsync(Account, "INBOX", 7, Ct);
        await _store.AddAsync([
            Message(1, "Lunch", "The quarterly invoice is attached.", daysAgo: 3),
            Message(2, "Trip", "We fly to Malmö on Friday.", "Åsa Lindqvist <asa@example.test>", daysAgo: 2),
            Message(3, "Spam", "Cheap invoice software!", "Spammer <spam@bad.test>", daysAgo: 1, seen: false),
            Message(4, "Mine", "invoice for someone else", owner: "bob"),
        ], Ct);

        Assert.Equal(["Spam", "Lunch"], await Search("invoice"));
        Assert.Equal(["Spam", "Lunch"], await Search("invoic"));
        Assert.Equal(["Trip"], await Search("malmo"));
        Assert.Equal(["Trip"], await Search("from:asa"));
        Assert.Equal(["Trip"], await Search("from:åsa friday"));
        Assert.Equal(["Lunch"], await Search("invoice -from:spammer"));
        Assert.Equal(["Lunch"], await Search("invoice -cheap"));
        Assert.Equal(["Spam", "Trip"], await Search("cheap OR malmo"));
        Assert.Equal(["Lunch"], await Search("\"quarterly invoice\""));
        Assert.Empty(await Search("\"invoice quarterly\""));
        Assert.Equal(["Lunch"], await Search("subject:lunch"));
        Assert.Equal(["Spam"], await Search("invoice is:unread"));
        Assert.Equal(["Spam", "Trip"], await Search($"after:{DateTime.UtcNow.AddDays(-2):yyyy-MM-dd}"));
        Assert.Equal(["Spam", "Trip"], await Search("-lunch"));
        Assert.Empty(await Search("\"!!\""));
        Assert.Equal(["Mine"], await Search("invoice", owner: "bob"));
    }

    [Fact]
    public async Task Only_the_given_folders_are_searched()
    {
        await _store.FolderAsync(Account, "INBOX", 7, Ct);
        await _store.FolderAsync(Account, "Sent", 7, Ct);
        await _store.FolderAsync(Other, "INBOX", 7, Ct);
        await _store.AddAsync([Message(1, "In", "apples"), Message(1, "Out", "apples", folder: "Sent"), Message(1, "Elsewhere", "apples", account: Other)], Ct);

        Assert.Equal(3, (await Search("apples")).Length);
        Assert.Equal(["Out"], await Search("apples", folders: new Dictionary<Guid, IReadOnlyCollection<string>> { [Account] = ["Sent"] }));
        Assert.Empty(await Search("apples", folders: new Dictionary<Guid, IReadOnlyCollection<string>>()));
    }

    [Fact]
    public async Task Messages_leave_the_index_with_their_uids_folder_or_account()
    {
        await _store.FolderAsync(Account, "INBOX", 7, Ct);
        await _store.AddAsync([Message(1, "One", "pears"), Message(2, "Two", "pears"), Message(3, "Three", "pears")], Ct);
        await _store.UpdateFlagsAsync(Account, "INBOX", [(2, new IndexedFlags(false, true, false))], Ct);
        var known = await _store.FolderAsync(Account, "INBOX", 7, Ct);
        Assert.Equal(new IndexedFlags(false, true, false), known[2]);

        await _store.DeleteUidsAsync(Account, "INBOX", [1], Ct);
        Assert.Equal(["Three", "Two"], await Search("pears"));

        // Another UIDVALIDITY: the old UIDs name other messages now.
        Assert.Empty(await _store.FolderAsync(Account, "INBOX", 8, Ct));
        Assert.Empty(await Search("pears"));

        await _store.AddAsync([Message(5, "Five", "pears")], Ct);
        Assert.Equal(1, (await _store.CountAsync(Account, Ct)).Messages);
        await _store.DeleteAccountAsync(Account, Ct);
        Assert.Equal(0, (await _store.CountAsync(null, Ct)).Messages);
        Assert.Empty(await _store.AccountsAsync(Ct));
    }

    [Fact]
    public void Fts_queries_quote_words_and_keep_fields()
    {
        Assert.Equal(("\"invoice\"* AND (sender : \"bob\"* OR sender : \"alice\"*)", "\"spam\"*"),
            SearchIndexStore.FtsQuery(SearchTerms.Parse("invoice from:bob OR from:alice -spam")));
        Assert.Equal(("\"say \"\"hi\"\"\"*", null), SearchIndexStore.FtsQuery(new MailSearch([[new SearchWord(SearchField.Any, "say \"hi\"", false)]])));
        Assert.Equal(("\"a\"*", null), SearchIndexStore.FtsQuery(SearchTerms.Parse("a OR -b")));
        Assert.Equal((null, null), SearchIndexStore.FtsQuery(SearchTerms.Parse("after:2026-01-01")));
    }

    [Fact]
    public void Account_choices_stay_within_the_admins()
    {
        var admin = new AppSettingsDto(true, true, true, 24, ["trash", "junk"]);
        var defaults = IndexSettings.Effective(admin, null);
        Assert.True(defaults.Enabled);
        Assert.Equal(24, defaults.Months);
        Assert.False(defaults.Includes("Trash", "trash"));
        Assert.False(defaults.Includes("[Gmail]/All Mail", "all"));
        Assert.True(defaults.Includes("INBOX", "inbox"));

        AccountIndexSettings Own(int? months, string? uses = null, string folders = "[]", bool enabled = true) =>
            new() { AccountId = Account, OwnerUserId = "alice", Enabled = enabled, Months = months, ExcludedUses = uses, ExcludedFolders = folders };
        Assert.Equal(6, IndexSettings.Effective(admin, Own(6)).Months);
        Assert.Equal(24, IndexSettings.Effective(admin, Own(120)).Months);
        Assert.Equal(24, IndexSettings.Effective(admin, Own(0)).Months);
        Assert.Equal(120, IndexSettings.Effective(admin with { SearchIndexMonths = 0 }, Own(120)).Months);
        Assert.Equal(0, IndexSettings.Effective(admin with { SearchIndexMonths = 0 }, Own(0)).Months);

        var own = IndexSettings.Effective(admin, Own(null, "sent", "[\"Lists/Old\"]"));
        Assert.True(own.Includes("Trash", "trash"));
        Assert.False(own.Includes("Sent", "sent"));
        Assert.False(own.Includes("Lists/Old", null));
        Assert.False(IndexSettings.Effective(admin, Own(null, enabled: false)).Enabled);
        Assert.False(IndexSettings.Effective(admin with { SearchIndex = false }, null).Enabled);

        Assert.Null(IndexSettings.Effective(admin with { SearchIndexMonths = 0 }, null).Since(DateTimeOffset.UtcNow));
        Assert.Equal(new DateOnly(2026, 6, 8), IndexSettings.Effective(admin, Own(6)).Since(new DateTimeOffset(2026, 12, 8, 10, 0, 0, TimeSpan.Zero)));
    }
}
