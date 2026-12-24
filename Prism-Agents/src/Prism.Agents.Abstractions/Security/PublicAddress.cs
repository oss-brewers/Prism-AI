using System.Net;
using System.Net.Sockets;

namespace Prism.Agents.Security;

/// <summary>The suite's one rule for which network addresses a destination chosen by a model, a tool or a tenant may be reached at (design 06,
/// section 8; SEC-11): a public unicast address and nothing else. It is the rule of Prism Gateway's <c>PublicEndpointGuard.IsPublic</c>, which
/// the core may not reference, written out here; a test holds the two to the same answers on the shared vectors and on every address class.
/// The outbound guard applies it to every address a name resolves to, and a sandbox's egress proxy to every destination (design 10, section 5).</summary>
/// <remarks>Refused: loopback, "this network" (0.0.0.0/8), private (RFC 1918), shared (100.64.0.0/10), link-local with the cloud metadata
/// address 169.254.169.254, protocol assignments (192.0.0.0/24), the 6to4 relay (192.88.99.0/24), benchmarking (198.18.0.0/15), the documentation
/// ranges, multicast, reserved and broadcast; in IPv6 everything outside the global unicast range 2000::/3 (loopback, unspecified, unique-local,
/// site-local, link-local, multicast, discard), the protocol assignments 2001::/23 with Teredo, documentation, and 6to4 (2002::/16). Every IPv6
/// form that carries an IPv4 address is refused, whatever the IPv4 address: IPv4-mapped (::ffff:a.b.c.d), IPv4-compatible (::a.b.c.d), NAT64
/// (64:ff9b::/96, 64:ff9b:1::/48), 6to4 and Teredo, because the address reached is not the one checked.</remarks>
public static class PublicAddress
{
    /// <summary>Whether an address is a public unicast address, which a destination may be reached at without being allowed by name.</summary>
    /// <param name="address">The address.</param>
    /// <returns>Whether it is public.</returns>
    public static bool IsPublic(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.IsIPv4MappedToIPv6)
        {
            return false;
        }

        return address.AddressFamily switch
        {
            AddressFamily.InterNetwork => IsPublicV4(address.GetAddressBytes()),
            AddressFamily.InterNetworkV6 => IsPublicV6(address.GetAddressBytes()),
            _ => false,
        };
    }

    private static bool IsPublicV4(byte[] a) => !(
        a[0] == 0 ||                                   // 0.0.0.0/8 "this network"
        a[0] == 10 ||                                  // 10.0.0.0/8 private
        (a[0] == 100 && (a[1] & 0xC0) == 64) ||        // 100.64.0.0/10 shared address space
        a[0] == 127 ||                                 // 127.0.0.0/8 loopback
        (a[0] == 169 && a[1] == 254) ||                // 169.254.0.0/16 link-local, cloud metadata
        (a[0] == 172 && (a[1] & 0xF0) == 16) ||        // 172.16.0.0/12 private
        (a[0] == 192 && a[1] == 0 && a[2] == 0) ||     // 192.0.0.0/24 protocol assignments
        (a[0] == 192 && a[1] == 0 && a[2] == 2) ||     // 192.0.2.0/24 documentation
        (a[0] == 192 && a[1] == 88 && a[2] == 99) ||   // 192.88.99.0/24 6to4 relay
        (a[0] == 192 && a[1] == 168) ||                // 192.168.0.0/16 private
        (a[0] == 198 && (a[1] & 0xFE) == 18) ||        // 198.18.0.0/15 benchmarking
        (a[0] == 198 && a[1] == 51 && a[2] == 100) ||  // 198.51.100.0/24 documentation
        (a[0] == 203 && a[1] == 0 && a[2] == 113) ||   // 203.0.113.0/24 documentation
        a[0] >= 224);                                  // 224.0.0.0/4 multicast, 240.0.0.0/4 reserved, broadcast

    private static bool IsPublicV6(byte[] a) =>
        (a[0] & 0xE0) == 0x20                                       // only 2000::/3, which leaves out ::/96, ::ffff:0:0/96, 64:ff9b::/96, 100::/64, fc00::/7, fe80::/10, ff00::/8
        && !(a[0] == 0x20 && a[1] == 0x01 && a[2] < 0x02)           // 2001::/23 protocol assignments, Teredo 2001::/32 among them
        && !(a[0] == 0x20 && a[1] == 0x01 && a[2] == 0x0D && a[3] == 0xB8) // 2001:db8::/32 documentation
        && !(a[0] == 0x20 && a[1] == 0x02)                          // 2002::/16 6to4, which carries an IPv4 address
        && !(a[0] == 0x3F && a[1] == 0xFF && (a[2] & 0xF0) == 0);   // 3fff::/20 documentation
}
