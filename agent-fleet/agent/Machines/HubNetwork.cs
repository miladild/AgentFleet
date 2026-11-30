using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace AgentFleet;

/// <summary>This machine's network addresses, for "tell the other computers to let this one in".</summary>
internal static class HubNetwork
{
    /// <summary>Every unicast address of every interface that is up, loopback included.</summary>
    public static IReadOnlyList<string> LocalAddresses()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(nic => nic.OperationalStatus == OperationalStatus.Up)
                .SelectMany(nic => nic.GetIPProperties().UnicastAddresses)
                .Select(address => address.Address.ToString())
                .ToList();
        }
        catch (NetworkInformationException)
        {
            return [];
        }
    }

    /// <summary>
    /// The private IPv4 addresses other machines on the home network would see this one as, the ones on an
    /// interface with a default gateway first (a VPN or virtual switch rarely has one).
    /// </summary>
    public static IReadOnlyList<string> PrivateIPv4()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(nic => nic.OperationalStatus == OperationalStatus.Up && nic.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .Select(nic => (Properties: nic.GetIPProperties(), Nic: nic))
                .SelectMany(entry => entry.Properties.UnicastAddresses
                    .Where(address => address.Address.AddressFamily == AddressFamily.InterNetwork && IsPrivate(address.Address))
                    .Select(address => (Address: address.Address.ToString(), HasGateway: entry.Properties.GatewayAddresses.Any(gateway =>
                        gateway.Address.AddressFamily == AddressFamily.InterNetwork && !gateway.Address.Equals(IPAddress.Any)))))
                .OrderByDescending(entry => entry.HasGateway)
                // The worker scripts take home-network addresses; a VPN mesh address goes last.
                .ThenBy(entry => entry.Address.StartsWith("100.", StringComparison.Ordinal))
                .Select(entry => entry.Address)
                .Distinct()
                .ToList();
        }
        catch (NetworkInformationException)
        {
            return [];
        }
    }

    /// <summary>RFC 1918 ranges, plus 100.64.0.0/10 which VPN meshes such as Tailscale use.</summary>
    public static bool IsPrivate(IPAddress address)
    {
        byte[] b = address.GetAddressBytes();
        return b.Length == 4 && (b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168) ||
                                 (b[0] == 100 && b[1] is >= 64 and <= 127));
    }
}
