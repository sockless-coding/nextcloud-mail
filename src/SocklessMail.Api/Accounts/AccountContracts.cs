using MimeKit;
using SocklessMail.Api.Mail;
using SocklessMail.Api.Tags;

namespace SocklessMail.Api.Accounts;

public sealed record ServerSettings(string Host, int Port, MailSecurity Security)
{
    public MailEndpoint ToEndpoint() => new(Host.Trim(), Port, Security);
}

/// <summary>
/// Create/update/test request. On update and test, an empty password keeps the stored one.
/// <para>A <see cref="SmtpUsername"/> gives SMTP its own login with <see cref="SmtpPassword"/>
/// (again, empty keeps the stored SMTP password); without one, SMTP logs in like IMAP.</para>
/// </summary>
public sealed record AccountInput(
    string DisplayName,
    string EmailAddress,
    string Username,
    string? Password,
    ServerSettings Imap,
    ServerSettings Smtp,
    string? SenderName = null,
    string? SmtpUsername = null,
    string? SmtpPassword = null)
{
    public bool SeparateSmtpLogin => !string.IsNullOrWhiteSpace(SmtpUsername);
}

public sealed record ConnectionTestInput(
    string DisplayName,
    string EmailAddress,
    string Username,
    string? Password,
    ServerSettings Imap,
    ServerSettings Smtp,
    Guid? AccountId,
    string? SmtpUsername = null,
    string? SmtpPassword = null)
{
    public AccountInput ToAccountInput() => new(DisplayName, EmailAddress, Username, Password, Imap, Smtp, null, SmtpUsername, SmtpPassword);
}

/// <summary>Input the stored account turned down (a separate SMTP login without any SMTP password); errors keyed by JSON field.</summary>
public sealed class AccountInputException(Dictionary<string, string[]> errors) : Exception("Invalid account input.")
{
    public Dictionary<string, string[]> Errors { get; } = errors;

    public static AccountInputException SmtpPasswordMissing() =>
        new(new() { ["smtpPassword"] = [L.T("Enter the SMTP password.")] });
}

public sealed record ReorderInput(IReadOnlyList<Guid> AccountIds);

/// <summary>Whether the account's mail is grouped into conversations.</summary>
public sealed record ConversationsInput(bool Enabled);

/// <summary>Whether new mail of the account shows desktop notifications.</summary>
public sealed record NotificationsInput(bool Enabled);

/// <summary>How the account is shown; none of it reaches the mail server. Empty values are cleared.</summary>
public sealed record AppearanceInput(string? Color, string? BadgeText, string? BadgeIcon, bool IncludeInUnified = true)
{
    /// <summary>The icons the app offers (frontend accountIcons.js); anything else is refused.</summary>
    public static readonly IReadOnlySet<string> Icons = new HashSet<string>(StringComparer.Ordinal)
    {
        "briefcase", "home", "school", "heart", "star", "cart", "account", "accountGroup", "bank", "rocket",
        "airplane", "music", "gamepad", "palette", "code", "book", "leaf", "paw", "coffee", "cog",
        "shield", "flash", "earth", "email",
    };

    public const int MaxBadgeLength = 16;

    /// <returns>Errors keyed by JSON field; empty when valid.</returns>
    public Dictionary<string, string[]> Validate()
    {
        var errors = new Dictionary<string, string[]>();
        if (!string.IsNullOrEmpty(Color) && !System.Text.RegularExpressions.Regex.IsMatch(Color, "^#[0-9a-fA-F]{6}$"))
        {
            errors["color"] = [L.T("Use a colour like #1a62d6.")];
        }

        // Up to three characters as people see them (an emoji with modifiers is one), and a byte cap.
        if (!string.IsNullOrEmpty(BadgeText)
            && (BadgeText.Length > MaxBadgeLength || new System.Globalization.StringInfo(BadgeText.Trim()).LengthInTextElements > 3))
        {
            errors["badgeText"] = [L.T("Use at most three characters.")];
        }

        if (!string.IsNullOrEmpty(BadgeIcon) && !Icons.Contains(BadgeIcon))
        {
            errors["badgeIcon"] = [L.T("Choose one of the offered icons.")];
        }

        return errors;
    }
}

/// <summary>What the API returns. Never contains the credential. <see cref="SmtpUsername"/> is null when SMTP logs in like IMAP.</summary>
public sealed record AccountDto(
    Guid Id,
    string DisplayName,
    string? SenderName,
    string EmailAddress,
    string Username,
    MailAuthMethod AuthMethod,
    ServerSettings Imap,
    ServerSettings Smtp,
    int SortOrder,
    TagStorage TagStorage,
    string? Color,
    string? BadgeText,
    string? BadgeIcon,
    bool IncludeInUnified,
    bool Conversations,
    bool Notifications,
    string? SmtpUsername)
{
    public static AccountDto From(MailAccount a) => new(
        a.Id, a.DisplayName, a.SenderName, a.EmailAddress, a.Username, a.AuthMethod,
        new ServerSettings(a.ImapHost, a.ImapPort, a.ImapSecurity),
        new ServerSettings(a.SmtpHost, a.SmtpPort, a.SmtpSecurity),
        a.SortOrder,
        a.TagStorage,
        a.Color,
        a.BadgeText,
        a.BadgeIcon,
        a.IncludeInUnified,
        a.Conversations,
        a.Notifications,
        a.SmtpUsername);
}

public static class AccountValidation
{
    public const int MaxPasswordLength = 1024;

    /// <returns>Errors keyed by JSON field path; empty when valid.</returns>
    public static Dictionary<string, string[]> Validate(AccountInput? input, bool passwordRequired)
    {
        var errors = new Dictionary<string, string[]>();
        if (input is null)
        {
            errors[""] = [L.T("A request body is required.")];
            return errors;
        }

        void Check(bool ok, string field, string message)
        {
            if (!ok && !errors.ContainsKey(field))
            {
                errors[field] = [message];
            }
        }

        Check(!string.IsNullOrWhiteSpace(input.DisplayName), "displayName", L.T("Enter a name for the account."));
        Check(input.DisplayName is null || input.DisplayName.Length <= 200, "displayName", L.T("Use at most 200 characters."));

        Check(input.SenderName is null || input.SenderName.Length <= 200, "senderName", L.T("Use at most 200 characters."));

        Check(IsEmailAddress(input.EmailAddress), "emailAddress", L.T("Enter a valid email address."));

        Check(!string.IsNullOrWhiteSpace(input.Username), "username", L.T("Enter the login name."));
        Check(input.Username is null || input.Username.Length <= 320, "username", L.T("Use at most 320 characters."));

        if (passwordRequired)
        {
            Check(!string.IsNullOrEmpty(input.Password), "password", L.T("Enter the password."));
        }

        Check(input.Password is null || input.Password.Length <= MaxPasswordLength, "password", L.T("The password is too long."));

        if (input.SeparateSmtpLogin)
        {
            Check(input.SmtpUsername!.Length <= 320, "smtpUsername", L.T("Use at most 320 characters."));
            if (passwordRequired)
            {
                Check(!string.IsNullOrEmpty(input.SmtpPassword), "smtpPassword", L.T("Enter the SMTP password."));
            }

            Check(input.SmtpPassword is null || input.SmtpPassword.Length <= MaxPasswordLength, "smtpPassword", L.T("The password is too long."));
        }

        ValidateServer(input.Imap, "imap", Check);
        ValidateServer(input.Smtp, "smtp", Check);
        return errors;
    }

    private static void ValidateServer(ServerSettings? server, string prefix, Action<bool, string, string> check)
    {
        if (server is null)
        {
            check(false, prefix, L.T("Server settings are required."));
            return;
        }

        var host = server.Host?.Trim() ?? "";
        check(host.Length is > 0 and <= 253, $"{prefix}.host", L.T("Enter the server name."));
        check(!host.Contains("://") && !host.Any(char.IsWhiteSpace) && !host.Contains('/'), $"{prefix}.host",
            L.T("Enter only the server name, without protocol or path."));
        check(server.Port is > 0 and <= 65535, $"{prefix}.port", L.T("Enter a port between 1 and 65535."));
        check(Enum.IsDefined(server.Security), $"{prefix}.security", L.T("Choose a security setting."));
    }

    private static bool IsEmailAddress(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= 320
        && MailboxAddress.TryParse(value, out var mailbox)
        && mailbox.Address == value.Trim()
        && mailbox.Address.Contains('@');
}
