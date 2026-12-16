using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Net.Smtp;
using MailKit.Security;

namespace SocklessMail.Api.Mail;

/// <summary>
/// Turns MailKit and socket exceptions into codes the UI can explain. Messages name the host and
/// port the user entered, never credentials, and do not echo server responses verbatim.
/// </summary>
public static class ConnectionErrors
{
    public static MailConnectionException Classify(Exception e, MailEndpoint endpoint, CertificateCheck? certificate, bool timedOut)
    {
        var where = $"{endpoint.Host}:{endpoint.Port}";
        return e switch
        {
            _ when timedOut => new("timeout",
                $"{where} did not answer in time. Check the host name, port and firewall.", e),

            AuthenticationException => new("auth_failed",
                L.T("The server rejected the username or password."), e),

            SslHandshakeException => new("tls_failed", TlsMessage(where, certificate), e),

            SocketException { SocketErrorCode: SocketError.ConnectionRefused } => new("connection_refused",
                $"{where} refused the connection. Check the port.", e),

            SocketException { SocketErrorCode: SocketError.HostNotFound or SocketError.NoData } => new("host_not_found",
                $"The server name \"{endpoint.Host}\" could not be resolved.", e),

            SocketException => new("host_unreachable",
                $"{where} could not be reached. Check the host name and your network.", e),

            NotSupportedException when e.Message.Contains("STARTTLS", StringComparison.OrdinalIgnoreCase) => new("starttls_unsupported",
                $"{where} does not support STARTTLS. Choose SSL/TLS or a different port.", e),

            NotSupportedException => new("auth_unsupported",
                L.T("The server does not offer a supported way to log in."), e),

            ImapProtocolException or SmtpProtocolException or ProtocolException or IOException => new("protocol_error",
                $"{where} answered with something unexpected. The port or security setting is probably wrong (typical: 993 with SSL/TLS or 143 with STARTTLS for IMAP, 465 with SSL/TLS or 587 with STARTTLS for SMTP).", e),

            ImapCommandException or SmtpCommandException => new("server_error",
                $"{where} reported an error. Try again later or check the account settings.", e),

            _ => new("unknown", L.T("Connecting to {server} failed unexpectedly.", ("server", where)), e),
        };
    }

    private static string TlsMessage(string where, CertificateCheck? check)
    {
        if (check is null || (check.Errors == SslPolicyErrors.None && check.ChainStatus == X509ChainStatusFlags.NoError))
        {
            return L.T("The secure connection to {server} failed. The port or security setting may be wrong.", ("server", where));
        }

        var problems = new List<string>();
        var trust = false;
        if (check.Errors.HasFlag(SslPolicyErrors.RemoteCertificateNotAvailable))
        {
            problems.Add(L.T("the server sent none"));
        }

        if (check.Errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch))
        {
            problems.Add(check.Subject is { } subject
                ? L.T("it was issued for {name}, a different host name", ("name", subject))
                : L.T("it was issued for a different host name"));
        }

        var status = check.ChainStatus;
        if (status.HasFlag(X509ChainStatusFlags.Revoked))
        {
            problems.Add(L.T("it has been revoked"));
        }

        if (status.HasFlag(X509ChainStatusFlags.NotTimeValid))
        {
            problems.Add(check.NotAfter is { } until && until < DateTime.UtcNow
                ? L.T("it expired on {date}", ("date", until.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)))
                : L.T("it is not valid yet, or a certificate of its chain has expired"));
        }

        if (status.HasFlag(X509ChainStatusFlags.UntrustedRoot))
        {
            trust = true;
            problems.Add(check.Issuer is { } issuer
                ? L.T("it comes from an authority that is not trusted ({issuer}), or is self-signed", ("issuer", issuer))
                : L.T("it comes from an authority that is not trusted, or is self-signed"));
        }

        if (status.HasFlag(X509ChainStatusFlags.PartialChain))
        {
            trust = true;
            problems.Add(check.Issuer is { } issuer
                ? L.T("no trusted authority was found for its issuer {issuer} (an intermediate certificate may be missing on the server)", ("issuer", issuer))
                : L.T("no trusted authority was found for its issuer (an intermediate certificate may be missing on the server)"));
        }

        if ((status & CertificateCheck.RevocationUnknown) != 0)
        {
            problems.Add(L.T("whether it was revoked could not be checked (strict revocation checks are on)"));
        }

        var known = X509ChainStatusFlags.Revoked | X509ChainStatusFlags.NotTimeValid | X509ChainStatusFlags.UntrustedRoot
            | X509ChainStatusFlags.PartialChain | CertificateCheck.RevocationUnknown;
        if ((status & ~known) != X509ChainStatusFlags.NoError)
        {
            problems.Add(L.T("its chain is not valid ({status})", ("status", (status & ~known).ToString())));
        }

        if (problems.Count == 0)
        {
            problems.Add(L.T("it is not trusted"));
        }

        var message = L.T("The certificate of {server} was rejected: {problems}.", ("server", where), ("problems", string.Join("; ", problems)));
        return trust
            ? message + " " + L.T("An administrator can trust its authority under Administration → Mail servers.")
            : message;
    }
}
