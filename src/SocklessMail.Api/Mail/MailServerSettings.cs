using System.Security.Cryptography.X509Certificates;
using SocklessMail.Api.Data;

namespace SocklessMail.Api.Mail;

/// <summary>
/// What admins decide about the mail servers users connect to: local addresses, extra trusted
/// certificate authorities, revocation checks and the trusted Authentication-Results servers.
/// Kept in memory for the synchronous paths that need them (address policy, TLS validation);
/// <see cref="MailServerSettingsStore"/> loads and saves them. The environment variables of
/// info.xml still apply and win where set, so existing registrations keep working.
/// </summary>
public sealed class MailServerSettings(SocklessMailOptions options)
{
    /// <param name="AllowLocalServers">Mail servers on private, loopback and CGNAT addresses are allowed.</param>
    /// <param name="StrictRevocation">A certificate whose revocation status cannot be checked is rejected (otherwise only a revoked one is).</param>
    /// <param name="TrustedCas">Certificates trusted as roots for mail servers, besides the system's.</param>
    /// <param name="BimiAuthServIds">See <see cref="SocklessMailOptions.BimiAuthServIds"/>.</param>
    public sealed record Values(bool AllowLocalServers, bool StrictRevocation, IReadOnlyList<X509Certificate2> TrustedCas, IReadOnlySet<string> BimiAuthServIds);

    private volatile Values _current = new(options.AllowLocalServers, false, [], options.BimiAuthServIds);

    public Values Current => _current;

    /// <summary>SOCKLESS_MAIL_ALLOW_LOCAL_SERVERS=true: local servers are allowed whatever is stored.</summary>
    public bool AllowLocalServersFromEnvironment => options.AllowLocalServers;

    /// <summary>SOCKLESS_MAIL_BIMI_AUTHSERV_IDS is set: it is used instead of what is stored.</summary>
    public bool BimiAuthServIdsFromEnvironment => options.BimiAuthServIds.Count > 0;

    /// <summary>Applies stored values (null when never saved).</summary>
    public void Apply(bool? allowLocalServers, bool? strictRevocation, string? trustedCasPem, string? bimiAuthServIds)
    {
        _current = new Values(
            options.AllowLocalServers || allowLocalServers == true,
            strictRevocation == true,
            ParseCertificates(trustedCasPem),
            BimiAuthServIdsFromEnvironment ? options.BimiAuthServIds : ParseIds(bimiAuthServIds));
    }

    public static IReadOnlyList<X509Certificate2> ParseCertificates(string? pem)
    {
        if (string.IsNullOrWhiteSpace(pem))
        {
            return [];
        }

        var collection = new X509Certificate2Collection();
        collection.ImportFromPem(pem);
        return [.. collection.DistinctBy(c => c.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256))];
    }

    public static IReadOnlySet<string> ParseIds(string? ids) =>
        (ids ?? "").Split([',', ' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
}

/// <summary>A trusted certificate as admins see it.</summary>
/// <param name="Id">SHA-256 fingerprint (hex), to remove it by.</param>
public sealed record TrustedCaDto(string Id, string Subject, string Issuer, DateTimeOffset NotBefore, DateTimeOffset NotAfter, bool IsAuthority);

/// <summary>What /api/admin/mail-servers shows.</summary>
public sealed record MailServerSettingsDto(
    bool AllowLocalServers, bool AllowLocalServersFromEnvironment, bool StrictRevocation,
    IReadOnlyList<TrustedCaDto> TrustedCas, IReadOnlyList<string> BimiAuthServIds, bool BimiAuthServIdsFromEnvironment);

/// <summary>Changes; a property left out keeps its value.</summary>
/// <param name="AddCertificates">PEM text with one or more certificates to trust.</param>
/// <param name="RemoveCertificates">Ids (<see cref="TrustedCaDto.Id"/>) of certificates to stop trusting.</param>
public sealed record MailServerSettingsInput(
    bool? AllowLocalServers, bool? StrictRevocation, string? AddCertificates, IReadOnlyList<string>? RemoveCertificates, IReadOnlyList<string>? BimiAuthServIds);

/// <summary>Loads and saves <see cref="MailServerSettings"/> with the other admin settings (<see cref="AppSettings"/>).</summary>
public sealed class MailServerSettingsStore(AppSettings settings, MailServerSettings current)
{
    public const int MaxCertificates = 50;
    public const int MaxPemLength = 512 * 1024;

    private const string AllowLocalServersKey = "allow_local_servers";
    private const string StrictRevocationKey = "strict_revocation";
    private const string TrustedCasKey = "trusted_cas";
    private const string BimiAuthServIdsKey = "bimi_authserv_ids";

    public async Task LoadAsync(CancellationToken ct)
    {
        current.Apply(
            await BoolAsync(AllowLocalServersKey, ct),
            await BoolAsync(StrictRevocationKey, ct),
            await settings.ValueAsync(TrustedCasKey, ct),
            await settings.ValueAsync(BimiAuthServIdsKey, ct));
    }

    public async Task<MailServerSettingsDto> GetAsync(CancellationToken ct)
    {
        await LoadAsync(ct);
        var values = current.Current;
        return new(
            values.AllowLocalServers, current.AllowLocalServersFromEnvironment, values.StrictRevocation,
            [.. values.TrustedCas.Select(ToDto)],
            [.. values.BimiAuthServIds.Order(StringComparer.OrdinalIgnoreCase)], current.BimiAuthServIdsFromEnvironment);
    }

    /// <exception cref="Mailbox.MailboxValidationException">The certificates or host names are not valid.</exception>
    public async Task<MailServerSettingsDto> SaveAsync(MailServerSettingsInput input, CancellationToken ct)
    {
        var changes = new Dictionary<string, string?>();
        if (input.AllowLocalServers is { } allow)
        {
            changes[AllowLocalServersKey] = allow ? "true" : "false";
        }

        if (input.StrictRevocation is { } strict)
        {
            changes[StrictRevocationKey] = strict ? "true" : "false";
        }

        if (input.AddCertificates is not null || input.RemoveCertificates is { Count: > 0 })
        {
            var certificates = MailServerSettings.ParseCertificates(await settings.ValueAsync(TrustedCasKey, ct)).ToList();
            if (input.RemoveCertificates is { Count: > 0 } remove)
            {
                var ids = remove.ToHashSet(StringComparer.OrdinalIgnoreCase);
                certificates.RemoveAll(c => ids.Contains(IdOf(c)));
            }

            if (input.AddCertificates is { } pem)
            {
                certificates.AddRange(ParseNew(pem));
            }

            certificates = [.. certificates.DistinctBy(IdOf)];
            if (certificates.Count > MaxCertificates)
            {
                throw new Mailbox.MailboxValidationException("addCertificates", L.T("At most {max} certificates can be trusted.", ("max", MaxCertificates)));
            }

            changes[TrustedCasKey] = certificates.Count == 0 ? null : string.Join('\n', certificates.Select(c => c.ExportCertificatePem()));
        }

        if (input.BimiAuthServIds is { } hosts)
        {
            var ids = hosts.SelectMany(h => MailServerSettings.ParseIds(h)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (ids.FirstOrDefault(id => Uri.CheckHostName(id) == UriHostNameType.Unknown) is { } invalid)
            {
                throw new Mailbox.MailboxValidationException("bimiAuthServIds", L.T("\"{host}\" is not a host name.", ("host", invalid)));
            }

            changes[BimiAuthServIdsKey] = ids.Count == 0 ? null : string.Join(',', ids);
        }

        if (changes.Count > 0)
        {
            await settings.SaveValuesAsync(changes, ct);
        }

        return await GetAsync(ct);
    }

    private static IEnumerable<X509Certificate2> ParseNew(string pem)
    {
        if (pem.Length > MaxPemLength)
        {
            throw new Mailbox.MailboxValidationException("addCertificates", L.T("The text is too long for certificates."));
        }

        IReadOnlyList<X509Certificate2> parsed;
        try
        {
            parsed = MailServerSettings.ParseCertificates(pem);
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            parsed = [];
        }

        if (parsed.Count == 0)
        {
            throw new Mailbox.MailboxValidationException("addCertificates",
                L.T("No certificate found. Paste one in PEM form, starting with \"-----BEGIN CERTIFICATE-----\"."));
        }

        return parsed;
    }

    private async Task<bool?> BoolAsync(string key, CancellationToken ct) =>
        await settings.ValueAsync(key, ct) switch
        {
            "true" => true,
            "false" => false,
            _ => null,
        };

    public static string IdOf(X509Certificate2 certificate) =>
        certificate.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256).ToLowerInvariant();

    private static TrustedCaDto ToDto(X509Certificate2 c) => new(
        IdOf(c), c.Subject, c.Issuer,
        new DateTimeOffset(c.NotBefore.ToUniversalTime(), TimeSpan.Zero), new DateTimeOffset(c.NotAfter.ToUniversalTime(), TimeSpan.Zero),
        c.Extensions.OfType<X509BasicConstraintsExtension>().Any(b => b.CertificateAuthority));
}
