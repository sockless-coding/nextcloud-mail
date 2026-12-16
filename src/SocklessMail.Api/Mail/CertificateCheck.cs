using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace SocklessMail.Api.Mail;

/// <summary>
/// The verdict on a mail server's certificate, with what is needed to explain a rejection.
/// </summary>
/// <param name="Errors">What TLS reported (the system's view, before the admin's settings).</param>
/// <param name="ChainStatus">The chain problems that remained after the admin's settings.</param>
public sealed record CertificateCheck(bool Accepted, SslPolicyErrors Errors, X509ChainStatusFlags ChainStatus, string? Subject, string? Issuer, DateTime? NotBefore, DateTime? NotAfter)
{
    /// <summary>Revocation could not be checked: no answer, or a CRL/OCSP address that cannot be fetched (e.g. ldap://).</summary>
    public const X509ChainStatusFlags RevocationUnknown = X509ChainStatusFlags.RevocationStatusUnknown | X509ChainStatusFlags.OfflineRevocation;

    /// <summary>
    /// Decides on a server certificate. Accepted as the system decides; otherwise, when the only
    /// problems are in the chain, the chain is judged again: the admin's trusted certificates count
    /// as roots, and unless revocation is strict, a revocation status that could not be checked is
    /// no reason to reject (a certificate that is revoked still is). A wrong host name or a missing
    /// certificate is always rejected.
    /// </summary>
    public static CertificateCheck Evaluate(X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors, MailServerSettings.Values settings)
    {
        using var owned = certificate is null or X509Certificate2 ? null : new X509Certificate2(certificate);
        var leaf = certificate as X509Certificate2 ?? owned;
        if (errors == SslPolicyErrors.None)
        {
            return Of(true, errors, X509ChainStatusFlags.NoError, leaf);
        }

        var status = Flags(chain);
        if (leaf is null || chain is null || (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) != SslPolicyErrors.None)
        {
            return Of(false, errors, status, leaf);
        }

        if ((status & (X509ChainStatusFlags.UntrustedRoot | X509ChainStatusFlags.PartialChain)) != 0 && settings.TrustedCas.Count > 0)
        {
            status = Rebuild(leaf, chain, settings.TrustedCas);
        }

        if (!settings.StrictRevocation)
        {
            status &= ~RevocationUnknown;
        }

        return Of(status == X509ChainStatusFlags.NoError, errors, status, leaf);
    }

    /// <summary>Builds the chain again with the admin's certificates as the trusted roots.</summary>
    private static X509ChainStatusFlags Rebuild(X509Certificate2 leaf, X509Chain? system, IReadOnlyList<X509Certificate2> roots)
    {
        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.AddRange(roots.ToArray());
        chain.ChainPolicy.ExtraStore.AddRange(roots.ToArray());
        if (system is not null)
        {
            // Intermediates the server sent (SslStream puts them in the ExtraStore) and those the system found.
            chain.ChainPolicy.ExtraStore.AddRange(system.ChainPolicy.ExtraStore);
            foreach (var element in system.ChainElements)
            {
                chain.ChainPolicy.ExtraStore.Add(element.Certificate);
            }
        }

        chain.ChainPolicy.RevocationMode = X509RevocationMode.Online;
        chain.ChainPolicy.RevocationFlag = X509RevocationFlag.ExcludeRoot;
        chain.ChainPolicy.UrlRetrievalTimeout = TimeSpan.FromSeconds(10);
        chain.Build(leaf);
        return Flags(chain);
    }

    private static X509ChainStatusFlags Flags(X509Chain? chain) =>
        chain?.ChainStatus.Aggregate(X509ChainStatusFlags.NoError, (all, s) => all | s.Status) ?? X509ChainStatusFlags.NoError;

    private static CertificateCheck Of(bool accepted, SslPolicyErrors errors, X509ChainStatusFlags status, X509Certificate2? leaf) =>
        new(accepted, errors, status, leaf?.GetNameInfo(X509NameType.SimpleName, false), leaf?.GetNameInfo(X509NameType.SimpleName, true),
            leaf?.NotBefore.ToUniversalTime(), leaf?.NotAfter.ToUniversalTime());
}
