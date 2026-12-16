using System.Net;
using System.Net.Sockets;

namespace SocklessMail.Api.Mail;

/// <summary>
/// Which IP addresses a user-supplied mail server may resolve to. Any Nextcloud user can make
/// this app open connections, so without a policy it would be a probe into the network it runs
/// in (HaRP, Nextcloud, cloud metadata endpoints). Private and loopback ranges need the admin
/// setting (<see cref="MailServerSettings"/>, or SOCKLESS_MAIL_ALLOW_LOCAL_SERVERS); link-local, multicast and unspecified addresses
/// are never allowed. IPv6 addresses that carry an IPv4 address (mapped, IPv4-compatible, NAT64,
/// 6to4) are judged by that address, since a gateway on the way turns them into it; Teredo, whose
/// IPv4 address cannot be told reliably, is never allowed.
/// </summary>
public sealed class ServerAddressPolicy(Func<bool> allowLocal)
{
    public ServerAddressPolicy(bool allowLocal) : this(() => allowLocal)
    {
    }

    /// <summary>
    /// For what a message names (remote images, BIMI logos, RDAP): never private addresses,
    /// whatever the admin allows, which is meant for the user's own mail servers.
    /// </summary>
    public static readonly ServerAddressPolicy PublicOnly = new(allowLocal: false);

    public bool IsAllowed(IPAddress address)
    {
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (IsTeredo(address))
            {
                return false;
            }

            if (EmbeddedIPv4(address) is { } embedded)
            {
                address = embedded;
            }
        }

        if (IsAlwaysBlocked(address))
        {
            return false;
        }

        return !IsLocal(address) || allowLocal();
    }

    /// <summary>The IPv4 address an IPv6 address stands for, if it is one of the forms that carry one.</summary>
    internal static IPAddress? EmbeddedIPv4(IPAddress a)
    {
        if (a.IsIPv4MappedToIPv6)
        {
            return a.MapToIPv4();
        }

        var b = a.GetAddressBytes();
        // ::a.b.c.d (IPv4-compatible, deprecated), except :: and ::1.
        if (b[..12].All(x => x == 0) && !(b[12] == 0 && b[13] == 0 && b[14] == 0 && b[15] <= 1))
        {
            return new IPAddress(b[12..16]);
        }

        // 64:ff9b::/96 (NAT64 well-known prefix).
        if (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xff && b[3] == 0x9b && b[4..12].All(x => x == 0))
        {
            return new IPAddress(b[12..16]);
        }

        // 2002:a.b.c.d::/48 (6to4).
        if (b[0] == 0x20 && b[1] == 0x02)
        {
            return new IPAddress(b[2..6]);
        }

        return null;
    }

    /// <summary>2001:0::/32.</summary>
    private static bool IsTeredo(IPAddress a)
    {
        var b = a.GetAddressBytes();
        return b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x00 && b[3] == 0x00;
    }

    private static bool IsAlwaysBlocked(IPAddress a)
    {
        if (a.Equals(IPAddress.Any) || a.Equals(IPAddress.IPv6Any) || a.Equals(IPAddress.Broadcast))
        {
            return true;
        }

        if (a.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return a.IsIPv6LinkLocal || a.IsIPv6Multicast || a.IsIPv6SiteLocal;
        }

        var b = a.GetAddressBytes();
        return b[0] == 0                          // 0.0.0.0/8 "this network"
            || (b[0] == 169 && b[1] == 254)      // link-local, incl. cloud metadata 169.254.169.254
            || b[0] >= 224;                       // multicast and reserved
    }

    private static bool IsLocal(IPAddress a)
    {
        if (IPAddress.IsLoopback(a))
        {
            return true;
        }

        if (a.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var v6 = a.GetAddressBytes();
            return a.IsIPv6UniqueLocal // fc00::/7
                // 64:ff9b:1::/48, local-use NAT64 (RFC 8215): a network's own translator, to anywhere.
                || (v6[0] == 0x00 && v6[1] == 0x64 && v6[2] == 0xff && v6[3] == 0x9b && v6[4] == 0x00 && v6[5] == 0x01);
        }

        var b = a.GetAddressBytes();
        return b[0] == 10
            || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
            || (b[0] == 192 && b[1] == 168)
            || (b[0] == 100 && b[1] >= 64 && b[1] <= 127); // carrier-grade NAT
    }
}
