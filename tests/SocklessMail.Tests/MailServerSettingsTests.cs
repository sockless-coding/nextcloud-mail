using System.Net;
using System.Net.Http.Json;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using SocklessMail.Api.Bimi;
using SocklessMail.Api.Mail;

namespace SocklessMail.Tests;

/// <summary>A CA of our own and a server certificate it issued, as an enterprise CA would.</summary>
internal sealed class TestAuthority : IDisposable
{
    public X509Certificate2 Root { get; }
    public X509Certificate2 Server { get; }

    public TestAuthority(string host = "mail.domain.local")
    {
        using var rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var rootRequest = new CertificateRequest("CN=Domain Local Root CA", rootKey, HashAlgorithmName.SHA256);
        rootRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        rootRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        rootRequest.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(rootRequest.PublicKey, false));
        var now = DateTimeOffset.UtcNow;
        Root = rootRequest.CreateSelfSigned(now.AddDays(-1), now.AddYears(5));

        using var serverKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var serverRequest = new CertificateRequest($"CN={host}", serverKey, HashAlgorithmName.SHA256);
        serverRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        serverRequest.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(Root, true, false));
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(host);
        serverRequest.CertificateExtensions.Add(names.Build());
        Server = serverRequest.Create(Root, now.AddDays(-1), now.AddYears(1), [1, 2, 3, 4]);
    }

    /// <summary>The chain as TLS builds it: system trust, revocation checked online.</summary>
    public X509Chain SystemChain()
    {
        var chain = new X509Chain();
        chain.ChainPolicy.RevocationMode = X509RevocationMode.Online;
        chain.ChainPolicy.ExtraStore.Add(Root);
        chain.Build(Server);
        return chain;
    }

    public void Dispose()
    {
        Root.Dispose();
        Server.Dispose();
    }
}

public sealed class CertificateCheckTests : IDisposable
{
    private readonly TestAuthority _ca = new();

    public void Dispose() => _ca.Dispose();

    private static MailServerSettings.Values Settings(bool strict = false, params X509Certificate2[] roots) =>
        new(false, strict, roots, new HashSet<string>());

    [Fact]
    public void An_unknown_authority_is_rejected_and_named()
    {
        using var chain = _ca.SystemChain();
        var check = CertificateCheck.Evaluate(_ca.Server, chain, SslPolicyErrors.RemoteCertificateChainErrors, Settings());

        Assert.False(check.Accepted);
        Assert.True((check.ChainStatus & (X509ChainStatusFlags.UntrustedRoot | X509ChainStatusFlags.PartialChain)) != 0, check.ChainStatus.ToString());
        Assert.Equal("Domain Local Root CA", check.Issuer);
        Assert.Equal("mail.domain.local", check.Subject);
    }

    [Fact]
    public void A_trusted_authority_is_accepted_although_revocation_cannot_be_checked()
    {
        // The server certificate names no CRL or OCSP address, so its revocation status is unknown.
        using var chain = _ca.SystemChain();
        var check = CertificateCheck.Evaluate(_ca.Server, chain, SslPolicyErrors.RemoteCertificateChainErrors, Settings(roots: _ca.Root));

        Assert.True(check.Accepted, check.ChainStatus.ToString());
    }

    [Fact]
    public void Strict_revocation_rejects_a_certificate_whose_status_is_unknown()
    {
        using var chain = _ca.SystemChain();
        var check = CertificateCheck.Evaluate(_ca.Server, chain, SslPolicyErrors.RemoteCertificateChainErrors, Settings(strict: true, _ca.Root));

        Assert.False(check.Accepted);
        Assert.NotEqual(X509ChainStatusFlags.NoError, check.ChainStatus & CertificateCheck.RevocationUnknown);
    }

    [Fact]
    public void A_wrong_host_name_is_rejected_even_from_a_trusted_authority()
    {
        using var chain = _ca.SystemChain();
        var check = CertificateCheck.Evaluate(_ca.Server, chain,
            SslPolicyErrors.RemoteCertificateNameMismatch | SslPolicyErrors.RemoteCertificateChainErrors, Settings(roots: _ca.Root));

        Assert.False(check.Accepted);
    }
}

public sealed class MailServerSettingsTests : IDisposable
{
    private readonly TestApp _app = new();
    private readonly TestAuthority _ca = new();
    private readonly HttpClient _root;

    public MailServerSettingsTests()
    {
        _app.Nextcloud.Responses["cloud/user"] = (HttpStatusCode.OK, """{"ocs":{"meta":{"status":"ok"},"data":{"id":"root","groups":["admin"]}}}""");
        _root = _app.ClientAs("root");
    }

    private CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _app.Dispose();
        _ca.Dispose();
    }

    [Fact]
    public async Task Admins_allow_local_servers_without_redeploying()
    {
        var policy = _app.Services.GetRequiredService<ServerAddressPolicy>();
        Assert.False(policy.IsAllowed(IPAddress.Parse("10.0.0.5")));

        var saved = await PutAsync(new { allowLocalServers = true });
        Assert.True(saved.GetProperty("allowLocalServers").GetBoolean());
        Assert.False(saved.GetProperty("allowLocalServersFromEnvironment").GetBoolean());
        Assert.True(policy.IsAllowed(IPAddress.Parse("10.0.0.5")));
        // Still never what a message names.
        Assert.False(ServerAddressPolicy.PublicOnly.IsAllowed(IPAddress.Parse("10.0.0.5")));

        await PutAsync(new { allowLocalServers = false });
        Assert.False(policy.IsAllowed(IPAddress.Parse("10.0.0.5")));
    }

    [Fact]
    public async Task The_environment_variable_still_forces_local_servers_on()
    {
        using var app = new TestApp(settings: new Dictionary<string, string> { ["SOCKLESS_MAIL_ALLOW_LOCAL_SERVERS"] = "true" });
        app.Nextcloud.Responses["cloud/user"] = _app.Nextcloud.Responses["cloud/user"];
        var root = app.ClientAs("root");
        (await root.PutAsJsonAsync("/api/admin/mail-servers", new { allowLocalServers = false }, Ct)).EnsureSuccessStatusCode();

        var settings = await root.GetFromJsonAsync<JsonElement>("/api/admin/mail-servers", Ct);
        Assert.True(settings.GetProperty("allowLocalServers").GetBoolean());
        Assert.True(settings.GetProperty("allowLocalServersFromEnvironment").GetBoolean());
        Assert.True(app.Services.GetRequiredService<ServerAddressPolicy>().IsAllowed(IPAddress.Parse("10.0.0.5")));
    }

    [Fact]
    public async Task Trusted_authorities_are_added_listed_used_and_removed()
    {
        var saved = await PutAsync(new { addCertificates = _ca.Root.ExportCertificatePem() + "\n" + _ca.Root.ExportCertificatePem() });
        var listed = Assert.Single(saved.GetProperty("trustedCas").EnumerateArray());
        Assert.Equal("CN=Domain Local Root CA", listed.GetProperty("subject").GetString());
        Assert.True(listed.GetProperty("isAuthority").GetBoolean());

        var values = _app.Services.GetRequiredService<MailServerSettings>().Current;
        using var chain = _ca.SystemChain();
        Assert.True(CertificateCheck.Evaluate(_ca.Server, chain, SslPolicyErrors.RemoteCertificateChainErrors, values).Accepted);

        // A restart reads them back.
        using (var again = new TestApp(_app.StorageDirectory))
        {
            _ = again.Services;
            Assert.Single(again.Services.GetRequiredService<MailServerSettings>().Current.TrustedCas);
        }

        saved = await PutAsync(new { removeCertificates = new[] { listed.GetProperty("id").GetString() } });
        Assert.Empty(saved.GetProperty("trustedCas").EnumerateArray());
        Assert.Empty(_app.Services.GetRequiredService<MailServerSettings>().Current.TrustedCas);
    }

    [Fact]
    public async Task Text_without_a_certificate_is_refused()
    {
        var response = await _root.PutAsJsonAsync("/api/admin/mail-servers", new { addCertificates = "-----BEGIN PRIVATE KEY-----\nAAAA\n-----END PRIVATE KEY-----" }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("addCertificates", await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Bimi_servers_are_saved_and_used()
    {
        var saved = await PutAsync(new { bimiAuthServIds = new[] { "mx.local.test, mx2.local.test" } });
        Assert.Equal(["mx.local.test", "mx2.local.test"], saved.GetProperty("bimiAuthServIds").EnumerateArray().Select(e => e.GetString()));
        Assert.Contains("mx2.local.test", _app.Services.GetRequiredService<MailServerSettings>().Current.BimiAuthServIds);
        Assert.NotNull(_app.Services.GetRequiredService<BimiSenders>());

        var bad = await _root.PutAsJsonAsync("/api/admin/mail-servers", new { bimiAuthServIds = new[] { "not a host!" } }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
    }

    [Fact]
    public async Task Users_cannot_change_them()
    {
        var alice = new TestApp(_app.StorageDirectory);
        using (alice)
        {
            alice.Nextcloud.Responses["cloud/user"] = (HttpStatusCode.OK, """{"ocs":{"meta":{"status":"ok"},"data":{"id":"alice","groups":[]}}}""");
            var response = await alice.ClientAs("alice").PutAsJsonAsync("/api/admin/mail-servers", new { allowLocalServers = true }, Ct);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
    }

    private async Task<JsonElement> PutAsync(object input)
    {
        var response = await _root.PutAsJsonAsync("/api/admin/mail-servers", input, Ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }
}
