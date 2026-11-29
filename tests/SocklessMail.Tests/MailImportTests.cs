using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using SocklessMail.Api.Accounts;
using static SocklessMail.Tests.AccountTestData;

namespace SocklessMail.Tests;

/// <summary>Stands in for the companion app: Mail's accounts per user, or "not installed".</summary>
internal sealed class FakeMailSource : INextcloudMailSource
{
    public bool CompanionInstalled { get; set; } = true;
    public bool MailInstalled { get; set; } = true;
    public Dictionary<string, List<(NextcloudMailAccount Account, NextcloudMailCredentials Credentials)>> Users { get; } = new();
    public List<int> CredentialReads { get; } = [];

    public Task<IReadOnlyList<NextcloudMailAccount>?> ListAsync(string userId, CancellationToken ct)
    {
        if (!CompanionInstalled)
        {
            throw new CompanionMissingException();
        }

        IReadOnlyList<NextcloudMailAccount>? accounts = MailInstalled
            ? Users.GetValueOrDefault(userId)?.Select(a => a.Account).ToList() ?? []
            : null;
        return Task.FromResult(accounts);
    }

    public Task<NextcloudMailCredentials?> CredentialsAsync(string userId, int id, CancellationToken ct)
    {
        CredentialReads.Add(id);
        return Task.FromResult(Users.GetValueOrDefault(userId)?.FirstOrDefault(a => a.Account.Id == id).Credentials);
    }

    public void Add(string userId, NextcloudMailAccount account, string? imapPassword, string? smtpPassword)
    {
        if (!Users.TryGetValue(userId, out var list))
        {
            Users[userId] = list = [];
        }

        list.Add((account, new NextcloudMailCredentials(account.Id, imapPassword, smtpPassword)));
    }

    public static NextcloudMailAccount Account(
        int id, string email, string host = "127.0.0.1", string sslMode = "ssl", string? smtpUser = null,
        string authMethod = "password", string protocol = "imap", bool hasPassword = true, bool hasSmtp = true, string? name = "Alice Example") =>
        new(id, name, email, authMethod, protocol, false,
            new NextcloudMailServer(host, 993, sslMode, email, hasPassword),
            hasSmtp ? new NextcloudMailServer(host, 587, "tls", smtpUser ?? email, hasPassword) : null);
}

public sealed class MailImportTests : IDisposable
{
    private readonly FakeMailSource _mail = new();
    private readonly TestApp _app;
    private readonly HttpClient _alice;
    private CancellationToken Ct => TestContext.Current.CancellationToken;

    public MailImportTests()
    {
        _app = new TestApp(services: s => s.AddSingleton<INextcloudMailSource>(_mail));
        _alice = _app.ClientAs("alice");
    }

    public void Dispose() => _app.Dispose();

    private async Task<JsonElement> ListAsync() =>
        await JsonAsync(await _alice.GetAsync("/api/import/nextcloud-mail", Ct));

    private static JsonElement Candidate(JsonElement list, int id) =>
        list.GetProperty("accounts").EnumerateArray().Single(a => a.GetProperty("id").GetInt32() == id);

    [Fact]
    public async Task Without_the_companion_the_list_says_so()
    {
        _mail.CompanionInstalled = false;
        var list = await ListAsync();
        Assert.Equal("companion_missing", list.GetProperty("availability").GetString());
        Assert.Empty(list.GetProperty("accounts").EnumerateArray());
    }

    [Fact]
    public async Task Without_nextcloud_mail_the_list_says_so()
    {
        _mail.MailInstalled = false;
        Assert.Equal("mail_missing", (await ListAsync()).GetProperty("availability").GetString());
    }

    [Fact]
    public async Task Accounts_are_described_with_what_can_be_imported()
    {
        _mail.Add("alice", FakeMailSource.Account(1, "ready@example.com"), "p", "p");
        _mail.Add("alice", FakeMailSource.Account(2, "relay@example.com", smtpUser: "relay-login"), "p", "q");
        _mail.Add("alice", FakeMailSource.Account(3, "me@gmail.com", host: "imap.gmail.com", authMethod: "xoauth2"), null, null);
        _mail.Add("alice", FakeMailSource.Account(4, "jmap@example.com", protocol: "jmap"), "p", "p");
        _mail.Add("alice", FakeMailSource.Account(5, "nopass@example.com", hasPassword: false), null, null);
        _mail.Add("alice", FakeMailSource.Account(6, "nosmtp@example.com", hasSmtp: false), "p", null);
        _mail.Add("alice", FakeMailSource.Account(7, "odd@example.com", sslMode: "quantum"), "p", "p");
        _mail.Add("alice", FakeMailSource.Account(8, "alice@example.com"), "p", "p");
        _mail.Add("alice", FakeMailSource.Account(9, "other@example.com", host: "mail.example.org", authMethod: "xoauth2"), null, null);
        await CreateAsync(_alice); // alice@example.com on 127.0.0.1: account 8 is already there

        var list = await ListAsync();
        Assert.Equal("available", list.GetProperty("availability").GetString());
        string Status(int id) => Candidate(list, id).GetProperty("status").GetString()!;

        Assert.Equal("ready", Status(1));
        Assert.Equal("ready", Status(2));
        Assert.Equal("signIn", Status(3));
        Assert.Equal("google", Candidate(list, 3).GetProperty("signInProvider").GetString());
        Assert.Equal("unsupported", Status(4));
        Assert.Contains("JMAP", Candidate(list, 4).GetProperty("reason").GetString());
        Assert.Equal("unsupported", Status(5));
        Assert.Equal("unsupported", Status(6));
        Assert.Equal("unsupported", Status(7));
        Assert.Equal("exists", Status(8));
        Assert.Equal("unsupported", Status(9));

        var ready = Candidate(list, 1);
        Assert.Equal("Alice Example", ready.GetProperty("senderName").GetString());
        Assert.Equal("sslTls", ready.GetProperty("imap").GetProperty("security").GetString());
        Assert.Equal("startTls", ready.GetProperty("smtp").GetProperty("security").GetString());
        Assert.Equal("relay-login", Candidate(list, 2).GetProperty("smtpUsername").GetString());

        // Listing reads no password, and other users' accounts are not shown.
        Assert.Empty(_mail.CredentialReads);
        _mail.Add("bob", FakeMailSource.Account(10, "bob@example.com"), "b", "b");
        Assert.DoesNotContain("bob@example.com", (await ListAsync()).ToString());
    }

    [Fact]
    public async Task Import_reports_what_it_could_not_import_and_saves_nothing_for_it()
    {
        _mail.Add("alice", FakeMailSource.Account(1, "ready@example.com"), Password, Password);
        _mail.Add("alice", FakeMailSource.Account(4, "jmap@example.com", protocol: "jmap"), "p", "p");

        var response = await _alice.PostAsJsonAsync("/api/import/nextcloud-mail", new { ids = new[] { 1, 4, 99 } }, Ct);
        var raw = await response.Content.ReadAsStringAsync(Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain(Password, raw);

        var results = JsonDocument.Parse(raw).RootElement.EnumerateArray().ToList();
        Assert.Equal([1, 4, 99], results.Select(r => r.GetProperty("id").GetInt32()));
        // Loopback is refused by the address policy before any connection is made.
        Assert.Equal("connection_failed", results[0].GetProperty("error").GetString());
        Assert.Equal("address_not_allowed", results[0].GetProperty("test").GetProperty("imap").GetProperty("errorCode").GetString());
        Assert.Equal("not_importable", results[1].GetProperty("error").GetString());
        Assert.Equal("not_found", results[2].GetProperty("error").GetString());

        // Only the ready account's passwords were read.
        Assert.Equal([1], _mail.CredentialReads);
        Assert.Empty((await JsonAsync(await _alice.GetAsync("/api/accounts", Ct))).EnumerateArray());
    }

    [Fact]
    public async Task Import_without_a_usable_password_is_refused()
    {
        // Listed with a password, but it cannot be decrypted any more (Mail's secret changed).
        _mail.Add("alice", FakeMailSource.Account(1, "ready@example.com"), null, null);

        var results = await JsonAsync(await _alice.PostAsJsonAsync("/api/import/nextcloud-mail", new { ids = new[] { 1 } }, Ct));
        Assert.Equal("no_password", results[0].GetProperty("error").GetString());
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("null")]
    public async Task Import_needs_ids(string ids)
    {
        var response = await _alice.PostAsync("/api/import/nextcloud-mail",
            new StringContent($"{{\"ids\":{ids}}}", System.Text.Encoding.UTF8, "application/json"), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Import_without_the_companion_says_so()
    {
        _mail.CompanionInstalled = false;
        var body = await JsonAsync(await _alice.PostAsJsonAsync("/api/import/nextcloud-mail", new { ids = new[] { 1 } }, Ct));
        Assert.Equal("companion_missing", body.GetProperty("availability").GetString());
    }
}
