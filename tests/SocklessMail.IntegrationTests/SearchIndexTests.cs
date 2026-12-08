using System.Net.Http.Json;
using System.Text.Json;
using MailKit;
using Microsoft.Extensions.DependencyInjection;
using MimeKit;
using SocklessMail.Api.Data;
using SocklessMail.Api.Search;
using static SocklessMail.IntegrationTests.MailApp;

namespace SocklessMail.IntegrationTests;

/// <summary>The search index (phase 29b): filled from Dovecot by indexer passes, searched across accounts.</summary>
public sealed class SearchIndexTests(DovecotFixture dovecot) : IDisposable
{
    private readonly MailApp _app = new();
    private CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _app.Dispose();

    private static MimeMessage Message(string subject, string body, DateTimeOffset date, string from = "carol@example.test")
    {
        var message = new MimeMessage { Subject = subject, Date = date, Body = new TextPart("plain") { Text = body } };
        message.From.Add(new MailboxAddress("Carol", from));
        message.To.Add(new MailboxAddress("", "someone@example.test"));
        return message;
    }

    [Fact]
    public async Task Message_text_is_found_across_accounts_within_the_chosen_range_and_folders()
    {
        var user = DovecotFixture.NewUser();
        var marker = $"q{Guid.NewGuid():N}"[..10];
        var now = DateTimeOffset.UtcNow;
        using (var imap = await dovecot.ConnectAsync(user))
        {
            await imap.Inbox.AppendAsync(Message("Weekly", $"The {marker}walnut harvest starts Monday.\n\nOn Friday Bob wrote:\n> {marker}quoted only", now.AddDays(-2)), MessageFlags.None, Ct);
            await imap.Inbox.AppendAsync(Message("Old news", $"{marker}walnut prices in 2020", now.AddYears(-3)), MessageFlags.Seen, Ct);
            var personal = imap.GetFolder(imap.PersonalNamespaces[0]);
            var trash = await personal.CreateAsync("Trash", true, Ct) ?? throw new InvalidOperationException();
            await trash.AppendAsync(Message("Thrown away", $"{marker}walnut leftovers", now.AddDays(-1)), MessageFlags.None, Ct);
            var lists = await personal.CreateAsync("Lists", true, Ct) ?? throw new InvalidOperationException();
            await lists.AppendAsync(Message("Digest", $"{marker}walnut recipes", now.AddDays(-3)), MessageFlags.None, Ct);
        }

        var client = _app.ClientAs("indexed");
        var account = await AddAccountAsync(client, dovecot, user);
        var indexer = _app.Services.GetRequiredService<SearchIndexer>();
        await indexer.RunAccountAsync(account, Ct);

        async Task<string?[]> Search(string query)
        {
            var result = await Json(await client.GetAsync($"/api/search?q={Uri.EscapeDataString(query)}&sort=date", Ct));
            Assert.True(result.GetProperty("indexed").GetBoolean());
            return result.GetProperty("hits").EnumerateArray().Select(h => h.GetProperty("message").GetProperty("subject").GetString()).ToArray();
        }

        // Text of mail never opened in the app; prefixes; Trash and older than 24 months left out by default.
        Assert.Equal(["Weekly", "Digest"], await Search($"{marker}walnut"));
        Assert.Equal(["Weekly"], await Search($"{marker}walnut harv"));
        Assert.Empty(await Search($"{marker}quoted"));
        Assert.Equal(["Digest"], await Search($"{marker}walnut recipes OR harvest -monday"));

        var state = await Json(await client.GetAsync($"/api/accounts/{account}/search-index", Ct));
        Assert.Equal(2, state.GetProperty("messages").GetInt32());
        Assert.Equal(0, state.GetProperty("pending").GetInt32());
        Assert.Equal(24, state.GetProperty("months").GetInt32());
        Assert.Equal(["junk", "trash"], state.GetProperty("excludedUses").EnumerateArray().Select(e => e.GetString()));

        // The account's own choices: everything the admin allows (all mail), Trash too, but not Lists.
        var admin = _app.Services.GetRequiredService<AppSettings>();
        await admin.SaveAsync((await admin.GetAsync(Ct)) with { SearchIndexMonths = 0 }, Ct);
        state = await Json(await client.PutAsJsonAsync($"/api/accounts/{account}/search-index",
            new { enabled = true, months = (int?)null, excludedUses = new[] { "junk" }, excludedFolders = new[] { "Lists" } }, Ct));
        Assert.Equal(0, state.GetProperty("months").GetInt32());
        await indexer.RunAccountAsync(account, Ct);
        Assert.Equal(["Thrown away", "Weekly", "Old news"], await Search($"{marker}walnut"));

        // A message deleted on the server leaves the index with the next pass.
        using (var imap = await dovecot.ConnectAsync(user))
        {
            await imap.Inbox.OpenAsync(FolderAccess.ReadWrite, Ct);
            var old = await imap.Inbox.SearchAsync(MailKit.Search.SearchQuery.SubjectContains("Old news"), Ct);
            await imap.Inbox.AddFlagsAsync(old, MessageFlags.Deleted, true, Ct);
            await imap.Inbox.ExpungeAsync(Ct);
        }

        await indexer.RunAccountAsync(account, Ct);
        Assert.Equal(["Thrown away", "Weekly"], await Search($"{marker}walnut"));

        // New mail since the last pass is found through the header cache (by its subject), but an
        // indexed message the index rules out (by its text) is not brought back by the cache.
        using (var imap = await dovecot.ConnectAsync(user))
        {
            await imap.Inbox.AppendAsync(Message($"{marker}walnut fresh", "Arrived after the pass", now), MessageFlags.None, Ct);
        }

        await Json(await client.GetAsync($"/api/accounts/{account}/folders/SU5CT1g/messages", Ct));
        Assert.Equal([$"{marker}walnut fresh", "Thrown away", "Weekly"], await Search($"{marker}walnut"));
        Assert.Equal([$"{marker}walnut fresh", "Thrown away"], await Search($"{marker}walnut -monday"));

        // Turned off for the account: its entries go, and the search falls back to the cache.
        await Json(await client.PutAsJsonAsync($"/api/accounts/{account}/search-index",
            new { enabled = false, months = (int?)null, excludedUses = (string[]?)null, excludedFolders = Array.Empty<string>() }, Ct));
        await indexer.RunAccountAsync(account, Ct);
        Assert.Equal(0, (await _app.Services.GetRequiredService<SearchIndexStore>().CountAsync(account, Ct)).Messages);
        var fallback = await Json(await client.GetAsync($"/api/search?q={marker}walnut", Ct));
        Assert.False(fallback.GetProperty("indexed").GetBoolean());

        var bad = await client.PutAsJsonAsync($"/api/accounts/{account}/search-index",
            new { enabled = true, months = 5000, excludedUses = (string[]?)null, excludedFolders = Array.Empty<string>() }, Ct);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, bad.StatusCode);
    }
}
