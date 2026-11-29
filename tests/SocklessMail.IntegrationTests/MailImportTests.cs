using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SocklessMail.Api.Accounts;
using SocklessMail.Api.Data;
using static SocklessMail.IntegrationTests.MailApp;

namespace SocklessMail.IntegrationTests;

/// <summary>Importing Nextcloud Mail accounts (companion replaced by a fixed list) into GreenMail-backed accounts.</summary>
public sealed class MailImportTests(GreenMailFixture mail) : IAsyncDisposable
{
    private sealed class FixedSource(IReadOnlyList<(NextcloudMailAccount Account, NextcloudMailCredentials Credentials)> accounts) : INextcloudMailSource
    {
        public Task<IReadOnlyList<NextcloudMailAccount>?> ListAsync(string userId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<NextcloudMailAccount>?>(accounts.Select(a => a.Account).ToList());

        public Task<NextcloudMailCredentials?> CredentialsAsync(string userId, int id, CancellationToken ct) =>
            Task.FromResult<NextcloudMailCredentials?>(accounts.FirstOrDefault(a => a.Account.Id == id).Credentials);
    }

    private MailApp? _app;
    private CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
        {
            await _app.DisposeAsync();
        }
    }

    private NextcloudMailAccount Account(int id, string email, string smtpUser) => new(
        id, "Imported Person", email, "password", "imap", false,
        new NextcloudMailServer(mail.Host, mail.Imap, "none", email, true),
        new NextcloudMailServer(mail.Host, mail.Smtp, "none", smtpUser, true));

    [Fact]
    public async Task Ready_accounts_are_imported_with_their_logins()
    {
        const string Password = GreenMailFixture.ActionsPassword;
        var source = new FixedSource(
        [
            (Account(1, "filer@example.test", "filer@example.test"), new NextcloudMailCredentials(1, Password, Password)),
            // SMTP logs in as another user: imported with a separate SMTP login.
            (Account(2, "invitee@example.test", GreenMailFixture.ReaderAddress), new NextcloudMailCredentials(2, Password, GreenMailFixture.ReaderPassword)),
            (Account(3, "summaries@example.test", "summaries@example.test"), new NextcloudMailCredentials(3, "wrong", "wrong")),
        ]);
        _app = new MailApp(s => s.AddSingleton<INextcloudMailSource>(source));
        var client = _app.ClientAs("import-user");

        var results = await Json(await client.PostAsJsonAsync("/api/import/nextcloud-mail", new { ids = new[] { 1, 2, 3 } }, Ct));

        Assert.Equal("filer@example.test", results[0].GetProperty("account").GetProperty("emailAddress").GetString());
        Assert.Equal("Imported Person", results[0].GetProperty("account").GetProperty("senderName").GetString());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, results[0].GetProperty("account").GetProperty("smtpUsername").ValueKind);
        Assert.Equal(GreenMailFixture.ReaderAddress, results[1].GetProperty("account").GetProperty("smtpUsername").GetString());
        Assert.Equal("connection_failed", results[2].GetProperty("error").GetString());
        Assert.Equal("auth_failed", results[2].GetProperty("test").GetProperty("imap").GetProperty("errorCode").GetString());

        // Saved with the passwords that were read, each where it belongs.
        await using (var scope = _app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MailDbContext>();
            var protector = scope.ServiceProvider.GetRequiredService<CredentialProtector>();
            var accounts = await db.Accounts.IgnoreQueryFilters().Where(a => a.OwnerUserId == "import-user").ToListAsync(Ct);
            Assert.Equal(2, accounts.Count);
            var relay = accounts.Single(a => a.EmailAddress == "invitee@example.test");
            Assert.Equal(GreenMailFixture.ReaderPassword, Assert.IsType<PasswordCredential>(protector.UnprotectSmtp(relay.Id, relay.ProtectedSmtpCredential!)).Password);
            Assert.Equal(Password, Assert.IsType<PasswordCredential>(protector.Unprotect(relay.Id, relay.ProtectedCredential)).Password);
        }

        // Listed again, the imported ones are already there.
        var list = await Json(await client.GetAsync("/api/import/nextcloud-mail", Ct));
        Assert.Equal(["exists", "exists", "ready"], list.GetProperty("accounts").EnumerateArray().Select(a => a.GetProperty("status").GetString()));
    }
}
