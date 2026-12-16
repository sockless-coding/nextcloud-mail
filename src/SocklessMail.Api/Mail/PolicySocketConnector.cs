using System.Net;
using System.Net.Sockets;

namespace SocklessMail.Api.Mail;

/// <summary>
/// Opens TCP connections to user-supplied hosts only after every resolved address passed
/// <see cref="ServerAddressPolicy"/>. Callers get the connected socket, so the address used is
/// the one that was checked (no DNS rebinding between check and connect). Used for mail servers
/// and for the remote image proxy.
/// </summary>
public sealed class PolicySocketConnector(ServerAddressPolicy policy)
{
    public async Task<Socket> ConnectAsync(string host, int port, CancellationToken ct)
    {
        IPAddress[] addresses;
        if (IPAddress.TryParse(host, out var literal))
        {
            addresses = [literal];
        }
        else
        {
            try
            {
                addresses = await Dns.GetHostAddressesAsync(host, ct);
            }
            catch (SocketException e)
            {
                throw new MailConnectionException("host_not_found", L.T("The server name \"{host}\" could not be resolved.", ("host", host)), e);
            }
        }

        var allowed = addresses.Where(policy.IsAllowed).ToArray();
        if (addresses.Length > 0 && allowed.Length == 0)
        {
            throw new MailConnectionException("address_not_allowed",
                L.T("\"{host}\" points to a private or reserved network address. An administrator can allow mail servers on local networks under Administration → Mail servers.", ("host", host)));
        }

        SocketException? last = null;
        foreach (var address in allowed)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                await socket.ConnectAsync(address, port, ct);
                return socket;
            }
            catch (SocketException e)
            {
                last = e;
                socket.Dispose();
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        throw last ?? new SocketException((int)SocketError.HostNotFound);
    }
}

/// <summary>HTTP clients that fetch from sender-chosen URLs (remote images, BIMI logos) through <see cref="PolicySocketConnector"/>.</summary>
public static class PolicyHttp
{
    private static readonly PolicySocketConnector PublicConnector = new(ServerAddressPolicy.PublicOnly);

    /// <summary>For what the user configured (key directories of their correspondents): the admin's address policy.</summary>
    public static SocketsHttpHandler CreateHandler(IServiceProvider services) =>
        Create(services.GetRequiredService<PolicySocketConnector>());

    /// <summary>
    /// For what a message names (remote images, BIMI logos, RDAP): public addresses only, even
    /// when local mail servers are allowed, so a message cannot make the server fetch from its own network.
    /// </summary>
    public static SocketsHttpHandler CreatePublicHandler(IServiceProvider services) => Create(PublicConnector);

    private static SocketsHttpHandler Create(PolicySocketConnector connector) => new()
    {
        AllowAutoRedirect = true,
        MaxAutomaticRedirections = 3,
        UseCookies = false,
        // An HTTP proxy would resolve the host itself and bypass the address policy.
        UseProxy = false,
        AutomaticDecompression = DecompressionMethods.All,
        ConnectCallback = async (context, ct) =>
        {
            var socket = await connector.ConnectAsync(context.DnsEndPoint.Host, context.DnsEndPoint.Port, ct);
            return new NetworkStream(socket, ownsSocket: true);
        },
    };
}
