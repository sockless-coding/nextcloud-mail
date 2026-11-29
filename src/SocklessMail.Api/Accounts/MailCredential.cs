using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.DataProtection;

namespace SocklessMail.Api.Accounts;

/// <summary>
/// What an account authenticates with. Stored only in encrypted form;
/// <see cref="MailAccount.AuthMethod"/> records which subtype it is.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(PasswordCredential), "password")]
[JsonDerivedType(typeof(OAuthCredential), "oauth")]
public abstract record MailCredential;

public sealed record PasswordCredential(string Password) : MailCredential
{
    // Keep the password out of logs and debugger displays.
    public override string ToString() => "PasswordCredential { Password = *** }";
}

/// <summary>An OAuth2 grant: the refresh token, from which access tokens are fetched as needed.</summary>
public sealed record OAuthCredential(string Provider, string RefreshToken) : MailCredential
{
    public override string ToString() => $"OAuthCredential {{ Provider = {Provider}, RefreshToken = *** }}";
}

/// <summary>
/// A current OAuth2 access token for one login (XOAUTH2). Never stored: resolved from an
/// <see cref="OAuthCredential"/> right before connecting (see <see cref="OAuth.MailLogins"/>).
/// </summary>
public sealed record AccessTokenCredential(string AccessToken) : MailCredential
{
    public override string ToString() => "AccessTokenCredential { AccessToken = *** }";
}

/// <summary>Thrown when a stored credential cannot be decrypted (key ring lost or key changed).</summary>
public sealed class CredentialUnavailableException(Exception inner)
    : Exception(L.T("The stored credential cannot be decrypted; the password has to be entered again."), inner);

public sealed class CredentialProtector(IDataProtectionProvider provider)
{
    // Bound to the account id: a ciphertext copied into another account's row does not decrypt.
    // The SMTP login has its own purpose, so neither ciphertext stands in for the other.
    private IDataProtector For(Guid accountId, string purpose = "SocklessMail.Credentials.v1") =>
        provider.CreateProtector(purpose, accountId.ToString("N"));

    private const string SmtpPurpose = "SocklessMail.SmtpCredentials.v1";

    public string Protect(Guid accountId, MailCredential credential) =>
        For(accountId).Protect(JsonSerializer.Serialize(credential));

    public MailCredential Unprotect(Guid accountId, string protectedCredential) =>
        Unprotect(For(accountId), protectedCredential);

    /// <summary>The password of a separate SMTP login (<see cref="MailAccount.ProtectedSmtpCredential"/>).</summary>
    public string ProtectSmtp(Guid accountId, PasswordCredential credential) =>
        For(accountId, SmtpPurpose).Protect(JsonSerializer.Serialize<MailCredential>(credential));

    public MailCredential UnprotectSmtp(Guid accountId, string protectedCredential) =>
        Unprotect(For(accountId, SmtpPurpose), protectedCredential);

    private static MailCredential Unprotect(IDataProtector protector, string protectedCredential)
    {
        try
        {
            return JsonSerializer.Deserialize<MailCredential>(protector.Unprotect(protectedCredential))
                   ?? throw new CryptographicException("Empty credential.");
        }
        catch (Exception e) when (e is CryptographicException or JsonException or FormatException)
        {
            throw new CredentialUnavailableException(e);
        }
    }
}
