using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using MailKit.Security;
using Microsoft.Extensions.DependencyInjection;
using SocklessMail.Api.Accounts;
using SocklessMail.Api.Mail;

namespace SocklessMail.Tests;

public sealed class MailConnectivityTests
{
    [Theory]
    [InlineData("93.184.215.14", true)]       // public
    [InlineData("2606:4700::1111", true)]     // public IPv6
    [InlineData("10.1.2.3", false)]
    [InlineData("172.16.0.1", false)]
    [InlineData("172.31.255.255", false)]
    [InlineData("172.32.0.1", true)]
    [InlineData("192.168.1.10", false)]
    [InlineData("100.64.0.1", false)]          // carrier-grade NAT
    [InlineData("127.0.0.1", false)]
    [InlineData("::1", false)]
    [InlineData("fd00::1", false)]             // unique local
    [InlineData("::ffff:10.0.0.1", false)]     // IPv4-mapped private
    [InlineData("::10.0.0.1", false)]          // IPv4-compatible private
    [InlineData("64:ff9b::a00:1", false)]      // NAT64 of 10.0.0.1
    [InlineData("64:ff9b::5db8:d70e", true)]   // NAT64 of a public address
    [InlineData("64:ff9b:1::1", false)]        // local-use NAT64
    [InlineData("2002:c0a8:010a::1", false)]   // 6to4 of 192.168.1.10
    [InlineData("2002:5db8:d70e::1", true)]    // 6to4 of a public address
    public void Local_addresses_need_the_admin_setting(string address, bool allowedByDefault)
    {
        var ip = IPAddress.Parse(address);
        Assert.Equal(allowedByDefault, new ServerAddressPolicy(allowLocal: false).IsAllowed(ip));
        Assert.True(new ServerAddressPolicy(allowLocal: true).IsAllowed(ip));
    }

    [Theory]
    [InlineData("169.254.169.254")]            // cloud metadata
    [InlineData("0.0.0.0")]
    [InlineData("224.0.0.1")]
    [InlineData("255.255.255.255")]
    [InlineData("fe80::1")]
    [InlineData("ff02::1")]
    [InlineData("::")]
    [InlineData("::ffff:169.254.169.254")]
    [InlineData("64:ff9b::a9fe:a9fe")]          // NAT64 of 169.254.169.254
    [InlineData("2002:a9fe:a9fe::1")]           // 6to4 of 169.254.169.254
    [InlineData("::169.254.169.254")]           // IPv4-compatible
    [InlineData("2001:0:4136:e378:8000:63bf:3fff:fdd2")] // Teredo
    public void Reserved_addresses_are_never_allowed(string address)
    {
        Assert.False(new ServerAddressPolicy(allowLocal: true).IsAllowed(IPAddress.Parse(address)));
    }

    [Theory]
    [InlineData("10.0.0.1")]
    [InlineData("127.0.0.1")]
    [InlineData("192.168.1.10")]
    [InlineData("fd00::1")]
    public void What_messages_name_never_reaches_local_addresses(string address)
    {
        Assert.False(ServerAddressPolicy.PublicOnly.IsAllowed(IPAddress.Parse(address)));
    }

    [Fact]
    public async Task Public_fetches_refuse_local_hosts_even_when_local_mail_servers_are_allowed()
    {
        var services = new ServiceCollection()
            .AddSingleton(new ServerAddressPolicy(allowLocal: true))
            .AddSingleton<PolicySocketConnector>()
            .BuildServiceProvider();
        using var client = new HttpClient(PolicyHttp.CreatePublicHandler(services));

        var e = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("http://127.0.0.1:9/pixel.png", TestContext.Current.CancellationToken));
        Assert.IsType<MailConnectionException>(e.InnerException);
    }

    private static readonly MailEndpoint Endpoint = new("mail.example.com", 993, MailSecurity.SslTls);

    public static TheoryData<Exception, string> Failures() => new()
    {
        { new AuthenticationException(), "auth_failed" },
        { new SocketException((int)SocketError.ConnectionRefused), "connection_refused" },
        { new SocketException((int)SocketError.HostNotFound), "host_not_found" },
        { new SocketException((int)SocketError.NetworkUnreachable), "host_unreachable" },
        { new NotSupportedException("The IMAP server does not support the STARTTLS extension."), "starttls_unsupported" },
        { new IOException("The server unexpectedly closed the connection."), "protocol_error" },
        { new InvalidOperationException(), "unknown" },
    };

    [Theory]
    [MemberData(nameof(Failures))]
    public void Failures_are_classified(Exception error, string code)
    {
        Assert.Equal(code, ConnectionErrors.Classify(error, Endpoint, null, timedOut: false).Code);
    }

    [Fact]
    public void Timeout_wins_over_the_exception_type()
    {
        Assert.Equal("timeout", ConnectionErrors.Classify(new IOException(), Endpoint, null, timedOut: true).Code);
    }

    [Theory]
    [InlineData(SslPolicyErrors.RemoteCertificateNameMismatch, X509ChainStatusFlags.NoError, "mail.other.test, a different host name")]
    [InlineData(SslPolicyErrors.RemoteCertificateChainErrors, X509ChainStatusFlags.UntrustedRoot, "authority that is not trusted (Corp CA)")]
    [InlineData(SslPolicyErrors.RemoteCertificateChainErrors, X509ChainStatusFlags.PartialChain, "intermediate certificate may be missing")]
    [InlineData(SslPolicyErrors.RemoteCertificateChainErrors, X509ChainStatusFlags.Revoked, "has been revoked")]
    [InlineData(SslPolicyErrors.RemoteCertificateChainErrors, X509ChainStatusFlags.RevocationStatusUnknown, "could not be checked")]
    [InlineData(SslPolicyErrors.RemoteCertificateChainErrors, X509ChainStatusFlags.NotTimeValid, "expired on 2020-01-31")]
    public void Certificate_problems_are_explained(SslPolicyErrors errors, X509ChainStatusFlags status, string expected)
    {
        var check = new CertificateCheck(false, errors, status, "mail.other.test", "Corp CA", new DateTime(2019, 1, 1), new DateTime(2020, 1, 31));
        var e = ConnectionErrors.Classify(new SslHandshakeException(), Endpoint, check, timedOut: false);
        Assert.Equal("tls_failed", e.Code);
        Assert.Contains(expected, e.Message);
        Assert.Equal(status is X509ChainStatusFlags.UntrustedRoot or X509ChainStatusFlags.PartialChain, e.Message.Contains("Administration"));
    }

    [Fact]
    public void Password_credential_does_not_print_its_password()
    {
        Assert.DoesNotContain("hunter2", new PasswordCredential("hunter2").ToString());
    }
}
