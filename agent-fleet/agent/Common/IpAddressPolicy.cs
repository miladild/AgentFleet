using System.Net;
using System.Net.Sockets;

namespace AgentFleet;

/// <summary>
/// Classifies IP addresses for the fleet's LAN-only rule: which addresses count as private, and which IPv4 address an
/// IPv6 address carries.
/// </summary>
internal static class IpAddressPolicy
{
    /// <summary>
    /// True for loopback and for the private ranges: RFC 1918, link-local, the 100.64.0.0/10 range that VPN meshes use, and
    /// the IPv6 link-local, unique-local and site-local ranges. An IPv4-mapped IPv6 address is judged by its IPv4 form.
    /// </summary>
    public static bool IsPrivate(IPAddress address)
    {
        if (IPAddress.IsLoopback(address))
        {
            return true;
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return address.IsIPv6LinkLocal || address.IsIPv6UniqueLocal || address.IsIPv6SiteLocal;
        }

        byte[] bytes = address.GetAddressBytes();
        return bytes[0] == 10 ||
               (bytes[0] == 172 && bytes[1] is >= 16 and <= 31) ||
               (bytes[0] == 192 && bytes[1] == 168) ||
               (bytes[0] == 169 && bytes[1] == 254) ||
               (bytes[0] == 100 && bytes[1] is >= 64 and <= 127);
    }

    /// <summary>
    /// The IPv4 address an IPv6 address carries, for the forms that reach one: IPv4-compatible (::/96), 6to4 (2002::/16) and
    /// NAT64 (64:ff9b::/96). Plain :: and ::1 return null so they keep their IPv6 classification. IsPrivate deliberately does
    /// not use this: the webhook notifier needs its answer unchanged.
    /// </summary>
    public static IPAddress? EmbeddedIPv4(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetworkV6 ||
            address.Equals(IPAddress.IPv6Any) ||
            address.Equals(IPAddress.IPv6Loopback))
        {
            return null;
        }

        byte[] bytes = address.GetAddressBytes();
        if (bytes[..12].All(b => b == 0))
        {
            return new IPAddress(bytes[12..16]);
        }

        if (bytes[0] == 0x20 && bytes[1] == 0x02)
        {
            return new IPAddress(bytes[2..6]);
        }

        if (bytes[0] == 0x00 && bytes[1] == 0x64 && bytes[2] == 0xff && bytes[3] == 0x9b && bytes[4..12].All(b => b == 0))
        {
            return new IPAddress(bytes[12..16]);
        }

        return null;
    }

    /// <summary>
    /// True for addresses that cannot name one host: 0.0.0.0/8 and the IPv6 unspecified address, multicast, and the IPv4
    /// broadcast address.
    /// </summary>
    public static bool IsUnspecifiedMulticastOrBroadcast(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return address.Equals(IPAddress.IPv6Any) || address.IsIPv6Multicast;
        }

        byte[] bytes = address.GetAddressBytes();
        return bytes[0] == 0 ||
               (bytes[0] is >= 224 and <= 239) ||
               address.Equals(IPAddress.Broadcast);
    }

    /// <summary>
    /// True for an IPv4 address on a home or office network: the RFC 1918 ranges, plus 100.64.0.0/10 which VPN meshes use.
    /// Unlike <see cref="IsPrivate"/> it is IPv4 only and does not count loopback or link-local addresses.
    /// </summary>
    public static bool IsLanIPv4(IPAddress address)
    {
        byte[] b = address.GetAddressBytes();
        return b.Length == 4 && (b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168) ||
                                 (b[0] == 100 && b[1] is >= 64 and <= 127));
    }
}
