using System.Net;
using System.Net.Sockets;

namespace AgentFleet;

/// <summary>
/// Decides which addresses the model-list check may contact. The check makes the backend send a request for whoever asks,
/// so it is limited to the machines the fleet already knows and to addresses on this computer or the local network.
/// </summary>
internal static class ModelListAddressPolicy
{
    private const string Refusal = "url must point at a machine in the fleet or at an address on this computer or the local network.";

    private static readonly string[] LocalNameSuffixes = [".local", ".lan", ".home.arpa", ".localdomain"];

    /// <summary>Looks up the addresses a host name points at.</summary>
    /// <param name="host">The host name.</param>
    /// <param name="cancellationToken">Cancels the lookup.</param>
    /// <returns>Every address the name resolves to.</returns>
    public delegate Task<IPAddress[]> Resolver(string host, CancellationToken cancellationToken);

    /// <summary>The system's name lookup.</summary>
    public static readonly Resolver SystemResolver = (host, token) => Dns.GetHostAddressesAsync(host, token);

    /// <summary>
    /// Why the backend may not contact this address, or null when it may. An address is allowed when it is plain http or
    /// https without a user name or password, and its host is a machine already in the fleet, a loopback or private
    /// network address, or a name that only exists on a local network (a single word, or ending in .local, .lan or
    /// .home.arpa) and that resolves only to private, loopback or link-local addresses.
    /// </summary>
    /// <param name="address">The address the caller asked for.</param>
    /// <param name="nodes">The machines in the fleet configuration.</param>
    /// <param name="resolve">Looks up a local name; a name that does not resolve is refused.</param>
    /// <param name="cancellationToken">Cancels the lookup.</param>
    /// <returns>A plain sentence for the caller, or null.</returns>
    public static async Task<string?> ProblemAsync(Uri address, IEnumerable<FleetNodeDefinition> nodes, Resolver resolve, CancellationToken cancellationToken)
    {
        if (address.Scheme is not ("http" or "https"))
        {
            return "url must be an http or https address.";
        }

        if (!string.IsNullOrEmpty(address.UserInfo))
        {
            return "url must not contain a user name or password.";
        }

        if (address.IsLoopback || nodes.Any(node => string.Equals(node.OpenAiEndpoint.Host, address.Host, StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        string host = address.DnsSafeHost.TrimEnd('.');
        bool allowed;
        if (IPAddress.TryParse(host, out IPAddress? ip))
        {
            allowed = IsPrivate(ip);
        }
        else if (!host.Contains('.', StringComparison.Ordinal) || LocalNameSuffixes.Any(suffix => host.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)))
        {
            allowed = await ResolvesOnlyToLocalAsync(host, resolve, cancellationToken);
        }
        else
        {
            allowed = false;
        }

        return allowed ? null : Refusal;
    }

    private static async Task<bool> ResolvesOnlyToLocalAsync(string host, Resolver resolve, CancellationToken cancellationToken)
    {
        try
        {
            IPAddress[] addresses = await resolve(host, cancellationToken);
            return addresses.Length > 0 && addresses.All(IsPrivate);
        }
        catch (Exception exception) when (exception is SocketException or ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    private static bool IsPrivate(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6)
        {
            ip = ip.MapToIPv4();
        }

        if (IPAddress.IsLoopback(ip))
        {
            return true;
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            // Link-local fe80::/10 and unique local fc00::/7.
            return ip.IsIPv6LinkLocal || (ip.GetAddressBytes()[0] & 0xFE) == 0xFC;
        }

        byte[] bytes = ip.GetAddressBytes();
        return bytes[0] == 10 ||
            (bytes[0] == 172 && bytes[1] is >= 16 and <= 31) ||
            (bytes[0] == 192 && bytes[1] == 168) ||
            (bytes[0] == 169 && bytes[1] == 254);
    }
}
