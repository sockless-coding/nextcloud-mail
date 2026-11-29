using System.Text.Json;
using SocklessMail.Api.AppApi;
using SocklessMail.Api.Mail;
using SocklessMail.Api.OAuth;

namespace SocklessMail.Api.Accounts;

// Importing accounts from Nextcloud Mail (app id "mail"). Mail encrypts its stored passwords with
// Nextcloud's secret, so they are read through the companion app (companion/socklessmail,
// MailAccountsController), which answers only this ExApp. Nothing is ever written to Mail.

/// <summary>An account as the companion describes it; no secrets.</summary>
public sealed record NextcloudMailAccount(
    int Id,
    string? Name,
    string Email,
    string AuthMethod,
    string Protocol,
    bool Provisioned,
    NextcloudMailServer Imap,
    NextcloudMailServer? Smtp);

/// <summary><see cref="SslMode"/> is Mail's (Horde's) value: ssl, tls (STARTTLS) or none.</summary>
public sealed record NextcloudMailServer(string Host, int Port, string SslMode, string? User, bool HasPassword);

/// <summary>The decrypted passwords of one account; null when not stored or not decryptable.</summary>
public sealed record NextcloudMailCredentials(int Id, string? ImapPassword, string? SmtpPassword)
{
    public override string ToString() => $"NextcloudMailCredentials {{ Id = {Id}, *** }}";
}

/// <summary>Where Mail's accounts come from: the companion app. Tests replace it.</summary>
public interface INextcloudMailSource
{
    /// <returns>null when Nextcloud Mail is not installed.</returns>
    /// <exception cref="CompanionMissingException">The companion app is not installed or not enabled.</exception>
    Task<IReadOnlyList<NextcloudMailAccount>?> ListAsync(string userId, CancellationToken ct);

    /// <returns>null when the account is not (or no longer) the user's.</returns>
    /// <exception cref="CompanionMissingException">The companion app is not installed or not enabled.</exception>
    Task<NextcloudMailCredentials?> CredentialsAsync(string userId, int id, CancellationToken ct);
}

public sealed class CompanionMissingException() : Exception("The companion app does not answer.");

public sealed class CompanionMailSource(NextcloudClient nextcloud) : INextcloudMailSource
{
    private const string Base = "apps/socklessmail/api/v1/mail-accounts";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed record ListResponse(bool MailInstalled, List<NextcloudMailAccount>? Accounts);

    public async Task<IReadOnlyList<NextcloudMailAccount>?> ListAsync(string userId, CancellationToken ct)
    {
        var data = await CallAsync(Base, userId, ct);
        var list = data.Deserialize<ListResponse>(Json);
        return list is { MailInstalled: true } ? list.Accounts ?? [] : null;
    }

    public async Task<NextcloudMailCredentials?> CredentialsAsync(string userId, int id, CancellationToken ct)
    {
        try
        {
            return (await CallAsync($"{Base}/{id}/credentials", userId, ct)).Deserialize<NextcloudMailCredentials>(Json);
        }
        catch (NextcloudApiException e) when (e.StatusCode == StatusCodes.Status404NotFound)
        {
            return null;
        }
    }

    private async Task<JsonElement> CallAsync(string path, string userId, CancellationToken ct)
    {
        try
        {
            return await nextcloud.OcsAsync(HttpMethod.Get, path, userId: userId, ct: ct);
        }
        // OCS answers 404 for the routes of an app that is not installed or not enabled; the
        // credentials route's own 404 is told apart by asking for the list first.
        catch (NextcloudApiException e) when (e.StatusCode == StatusCodes.Status404NotFound && path == Base)
        {
            throw new CompanionMissingException();
        }
    }
}

/// <summary>Serialized camelCase like every enum of the API (Program.cs).</summary>
public enum MailImportStatus
{
    /// <summary>Can be imported with its stored passwords.</summary>
    Ready,

    /// <summary>Already one of the user's accounts.</summary>
    Exists,

    /// <summary>Signs in with OAuth: the user signs in again with <see cref="MailImportCandidate.SignInProvider"/>.</summary>
    SignIn,

    Unsupported,
}

public sealed record MailImportCandidate(
    int Id,
    string EmailAddress,
    string? SenderName,
    string Username,
    string? SmtpUsername,
    ServerSettings? Imap,
    ServerSettings? Smtp,
    bool Provisioned,
    MailImportStatus Status,
    string? Reason,
    string? SignInProvider);

/// <param name="Availability">available, companion_missing or mail_missing.</param>
public sealed record MailImportList(string Availability, IReadOnlyList<MailImportCandidate> Accounts);

public sealed record MailImportInput(IReadOnlyList<int>? Ids);

/// <summary>One requested account: imported (<see cref="Account"/>) or why not (<see cref="Error"/>, and the test that failed).</summary>
public sealed record MailImportResult(int Id, AccountDto? Account, string? Error, string? Message, ConnectionTestResult? Test);

public sealed class MailImporter(
    INextcloudMailSource source, AccountService accounts, ConnectionTester tester, OAuthProviderCatalog providers, ILogger<MailImporter> logger)
{
    public const int MaxPerImport = 20;

    /// <exception cref="CompanionMissingException">The companion app is not there.</exception>
    public async Task<MailImportList> ListAsync(string userId, CancellationToken ct)
    {
        var mail = await source.ListAsync(userId, ct);
        if (mail is null)
        {
            return new MailImportList("mail_missing", []);
        }

        var existing = await accounts.ListAsync(userId, ct);
        return new MailImportList("available", mail.Select(a => Describe(a, existing)).ToList());
    }

    /// <summary>
    /// Imports the requested accounts that are ready: reads their passwords, tests both logins
    /// (in parallel) and saves the ones that connect. Others are reported, nothing is saved for them.
    /// </summary>
    /// <exception cref="CompanionMissingException">The companion app is not there.</exception>
    public async Task<IReadOnlyList<MailImportResult>> ImportAsync(string userId, IReadOnlyList<int> ids, CancellationToken ct)
    {
        var mail = await source.ListAsync(userId, ct) ?? [];
        var existing = await accounts.ListAsync(userId, ct);
        var results = new List<MailImportResult>();
        var pending = new List<(int Id, AccountInput Input, Task<ConnectionTestResult> Test)>();

        foreach (var id in ids.Distinct())
        {
            var account = mail.FirstOrDefault(a => a.Id == id);
            if (account is null)
            {
                results.Add(new MailImportResult(id, null, "not_found", L.T("This account is no longer in Nextcloud Mail."), null));
                continue;
            }

            var candidate = Describe(account, existing);
            if (candidate.Status != MailImportStatus.Ready)
            {
                results.Add(new MailImportResult(id, null, "not_importable",
                    candidate.Reason ?? L.T("This account cannot be imported."), null));
                continue;
            }

            var credentials = await source.CredentialsAsync(userId, id, ct);
            if (credentials?.ImapPassword is not { Length: > 0 } imapPassword || credentials.SmtpPassword is not { Length: > 0 } smtpPassword)
            {
                results.Add(new MailImportResult(id, null, "no_password",
                    L.T("Nextcloud Mail has no usable password for this account. Add it here with its password."), null));
                continue;
            }

            var input = InputFor(candidate, imapPassword, smtpPassword);
            if (AccountValidation.Validate(input, passwordRequired: true) is { Count: > 0 } errors)
            {
                results.Add(new MailImportResult(id, null, "invalid", errors.First().Value[0], null));
                continue;
            }

            pending.Add((id, input, tester.TestAsync(
                input.Imap.ToEndpoint(), input.Username, new PasswordCredential(imapPassword),
                input.Smtp.ToEndpoint(), input.SmtpUsername ?? input.Username, new PasswordCredential(smtpPassword), ct)));
        }

        foreach (var (id, input, test) in pending)
        {
            var result = await test;
            if (!result.Ok)
            {
                results.Add(new MailImportResult(id, null, "connection_failed", null, result));
                continue;
            }

            try
            {
                var created = await accounts.CreateAsync(userId, input, ct);
                logger.LogInformation("Imported Nextcloud Mail account {MailAccountId} as {AccountId}", id, created.Id);
                results.Add(new MailImportResult(id, AccountDto.From(created), null, null, null));
            }
            catch (AccountLimitException e)
            {
                results.Add(new MailImportResult(id, null, "account_limit", e.Message, null));
            }
        }

        return results.OrderBy(r => ids.ToList().IndexOf(r.Id)).ToList();
    }

    /// <summary>
    /// The new account: named by its address (Mail has no account name; its "name" is the sender
    /// name), with a separate SMTP login when SMTP's name or password differs from IMAP's.
    /// </summary>
    private static AccountInput InputFor(MailImportCandidate candidate, string imapPassword, string smtpPassword)
    {
        var separate = candidate.SmtpUsername != candidate.Username || smtpPassword != imapPassword;
        return new AccountInput(
            candidate.EmailAddress,
            candidate.EmailAddress,
            candidate.Username,
            imapPassword,
            candidate.Imap!,
            candidate.Smtp!,
            candidate.SenderName,
            separate ? candidate.SmtpUsername : null,
            separate ? smtpPassword : null);
    }

    private MailImportCandidate Describe(NextcloudMailAccount account, IReadOnlyList<MailAccount> existing)
    {
        var imap = Server(account.Imap);
        var smtp = account.Smtp is { } s ? Server(s) : null;
        var username = account.Imap.User?.Trim() ?? "";
        var smtpUsername = account.Smtp?.User?.Trim();
        var senderName = string.IsNullOrWhiteSpace(account.Name) ? null : account.Name.Trim();

        MailImportCandidate As(MailImportStatus status, string? reason = null, string? provider = null) => new(
            account.Id, account.Email, senderName, username, smtpUsername, imap, smtp, account.Provisioned, status, reason, provider);

        var duplicate = existing.Any(a =>
            string.Equals(a.EmailAddress, account.Email, StringComparison.OrdinalIgnoreCase)
            && string.Equals(a.ImapHost, account.Imap.Host, StringComparison.OrdinalIgnoreCase)
            && (string.Equals(a.Username, username, StringComparison.OrdinalIgnoreCase) || a.AuthMethod == MailAuthMethod.OAuth2));
        if (duplicate)
        {
            return As(MailImportStatus.Exists);
        }

        if (!string.Equals(account.Protocol, "imap", StringComparison.OrdinalIgnoreCase))
        {
            return As(MailImportStatus.Unsupported, L.T("This account uses JMAP; Sockless Mail only works with IMAP."));
        }

        if (!string.Equals(account.AuthMethod, "password", StringComparison.OrdinalIgnoreCase))
        {
            var provider = providers.All.FirstOrDefault(p => string.Equals(p.Imap.Host, account.Imap.Host, StringComparison.OrdinalIgnoreCase));
            return provider is null
                ? As(MailImportStatus.Unsupported, L.T("This account signs in through a provider Sockless Mail does not support."))
                : As(MailImportStatus.SignIn, L.T("Signs in with {provider}.", ("provider", provider.Name)), provider.Id);
        }

        if (account.Smtp is null)
        {
            return As(MailImportStatus.Unsupported, L.T("This account has no outgoing mail server."));
        }

        if (imap is null || smtp is null)
        {
            return As(MailImportStatus.Unsupported, L.T("A server's security setting is not one Sockless Mail knows."));
        }

        if (string.IsNullOrEmpty(smtpUsername))
        {
            return As(MailImportStatus.Unsupported, L.T("This account sends mail without logging in, which Sockless Mail does not support."));
        }

        if (!account.Imap.HasPassword || !account.Smtp.HasPassword)
        {
            return As(MailImportStatus.Unsupported, L.T("Nextcloud Mail has no stored password for this account. Add it here with its password."));
        }

        return As(MailImportStatus.Ready);
    }

    private static ServerSettings? Server(NextcloudMailServer server)
    {
        MailSecurity? security = server.SslMode?.ToLowerInvariant() switch
        {
            "ssl" => MailSecurity.SslTls,
            "tls" => MailSecurity.StartTls,
            "none" or "" or null => MailSecurity.None,
            _ => null,
        };
        return security is { } known ? new ServerSettings(server.Host.Trim(), server.Port, known) : null;
    }
}
