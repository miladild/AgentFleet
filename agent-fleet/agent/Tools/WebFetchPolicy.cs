using System.Net;
using System.Net.Sockets;

namespace AgentFleet;

/// <summary>
/// Decides which hosts and addresses a web_fetch call may reach: public internet addresses, plus any host the allow lists name.
/// </summary>
internal static class WebFetchPolicy
{
    private static readonly string[] LocalSuffixes = [".local", ".lan", ".internal", ".localhost"];

    /// <summary>Checks the internal host names an allow list names. The rule lives in WebFetchHosts.</summary>
    public static IReadOnlyList<string> NormalizeAllowedInternalHosts(IReadOnlyList<string>? hosts) =>
        WebFetchHosts.NormalizeAllowedInternalHosts(hosts);

    /// <summary>Checks the host names and addresses an allow list names. The rule lives in WebFetchHosts.</summary>
    public static IReadOnlyList<string> NormalizeAllowedHosts(IReadOnlyList<string>? hosts) =>
        WebFetchHosts.NormalizeAllowedHosts(hosts);

    /// <summary>
    /// Tells whether a host is on the allow list. An empty list allows every host, and an entry starting with *. matches the subdomains of that domain.
    /// </summary>
    public static bool IsAllowedHost(string host, IReadOnlyList<string> allowedHosts)
    {
        string canonical = WebFetchHosts.CanonicalHost(host);
        return allowedHosts.Count == 0 || allowedHosts.Any(entry =>
        {
            string allowed = WebFetchHosts.CanonicalHost(entry);
            return allowed.StartsWith("*.", StringComparison.Ordinal)
                ? canonical.EndsWith(allowed[1..], StringComparison.OrdinalIgnoreCase)
                : string.Equals(canonical, allowed, StringComparison.OrdinalIgnoreCase);
        });
    }

    /// <summary>
    /// Tells whether a host is named on the list of internal hosts that web_fetch may reach.
    /// </summary>
    public static bool IsAllowedInternalHost(string host, IReadOnlyList<string> allowedHosts) =>
        allowedHosts.Any(allowed => string.Equals(WebFetchHosts.CanonicalHost(host), WebFetchHosts.CanonicalHost(allowed), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Returns the host when the URL names a fleet node or a local-only name, which must be refused; otherwise returns null.
    /// </summary>
    public static string? Problem(Uri uri, FleetConfig config)
    {
        string host = WebFetchHosts.CanonicalHost(uri.IdnHost);
        (HashSet<string> nodeHosts, HashSet<string> nodeAddresses) = FleetNodeDestinations(config);
        if (nodeHosts.Contains(host) || (IPAddress.TryParse(host, out IPAddress? literal) && nodeAddresses.Contains(WebFetchHosts.CanonicalHost(literal.ToString()))))
        {
            return host;
        }

        if (IPAddress.TryParse(host, out _))
        {
            return null;
        }

        bool explicitlyAllowed = IsAllowedInternalHost(host, config.WebFetchAllowedInternalHosts);
        string name = host.TrimEnd('.');
        if (!explicitlyAllowed && (!name.Contains('.') || LocalSuffixes.Any(suffix => name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))))
        {
            return host;
        }

        return null;
    }

    /// <summary>
    /// Tells whether a resolved address must not be fetched: a fleet node, an unspecified, multicast or broadcast address, or a private address the allow lists do not name. An IPv6 address that embeds an IPv4 address is judged by the IPv4 address too.
    /// </summary>
    public static bool IsBlockedAddress(IPAddress address, Uri uri, FleetConfig config, IReadOnlySet<string> fleetNodeAddresses)
    {
        if (IsBlockedTarget(address, address, uri, config, fleetNodeAddresses))
        {
            return true;
        }

        // An IPv6 form that carries an IPv4 address reaches that IPv4 address, so it is judged by it too.
        IPAddress? embedded = IpAddressPolicy.EmbeddedIPv4(address);
        return embedded is not null && IsBlockedTarget(embedded, address, uri, config, fleetNodeAddresses);
    }

    // The allow-list may name the host, the requested address or the embedded IPv4 address.
    private static bool IsBlockedTarget(
        IPAddress target,
        IPAddress requested,
        Uri uri,
        FleetConfig config,
        IReadOnlySet<string> fleetNodeAddresses)
    {
        if (fleetNodeAddresses.Contains(WebFetchHosts.CanonicalHost(target.ToString())) || IpAddressPolicy.IsUnspecifiedMulticastOrBroadcast(target))
        {
            return true;
        }

        return IpAddressPolicy.IsPrivate(target) &&
               !IsAllowedInternalHost(uri.IdnHost, config.WebFetchAllowedInternalHosts) &&
               !IsAllowedInternalHost(requested.ToString(), config.WebFetchAllowedInternalHosts) &&
               !IsAllowedInternalHost(target.ToString(), config.WebFetchAllowedInternalHosts);
    }

    /// <summary>
    /// A fleet node configured by host name is blocked by the addresses that name resolves to, so an alias for the node cannot be fetched. A lookup that fails is ignored, so an unresolvable node name never blocks an ordinary page; the cancellation token bounds how long the lookups can take.
    /// </summary>
    public static async Task<IReadOnlySet<string>> FleetNodeAddressesAsync(
        FleetConfig config,
        Func<string, CancellationToken, Task<IPAddress[]>> resolve,
        CancellationToken cancellationToken)
    {
        (HashSet<string> hosts, HashSet<string> addresses) = FleetNodeDestinations(config);
        foreach (string host in hosts)
        {
            if (IPAddress.TryParse(host, out _))
            {
                continue;
            }

            try
            {
                foreach (IPAddress address in await resolve(host, cancellationToken))
                {
                    addresses.Add(WebFetchHosts.CanonicalHost(address.ToString()));
                }
            }
            catch (Exception)
            {
                // A node name that cannot be resolved has no address to block.
            }
        }

        return addresses;
    }

    /// <summary>
    /// Turns a host name or an IP literal into its addresses. A literal is returned as it is, without a DNS lookup.
    /// </summary>
    public static Task<IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken) =>
        IPAddress.TryParse(host.Trim('[', ']'), out IPAddress? literal)
            ? Task.FromResult(new[] { literal })
            : Dns.GetHostAddressesAsync(host, cancellationToken);

    /// <summary>
    /// Builds the HTTP handler that connects only to the addresses already checked, follows no redirects itself and never uses a proxy.
    /// </summary>
    public static SocketsHttpHandler CreateHandler(Uri uri, IReadOnlyList<IPAddress> checkedAddresses) => new()
    {
        AllowAutoRedirect = false,
        UseProxy = false,
        ConnectCallback = (context, cancellationToken) =>
        {
            if (!string.Equals(WebFetchHosts.CanonicalHost(context.DnsEndPoint.Host), WebFetchHosts.CanonicalHost(uri.IdnHost), StringComparison.OrdinalIgnoreCase))
            {
                throw new HttpRequestException("The connection host did not match the checked web_fetch URL.");
            }

            return ConnectToCheckedAddressesAsync(context.DnsEndPoint, checkedAddresses, ConnectSocketAsync, cancellationToken);
        }
    };

    /// <summary>
    /// Connects to the checked addresses in order and returns the first connection that succeeds; throws when none do.
    /// </summary>
    internal static async ValueTask<Stream> ConnectToCheckedAddressesAsync(
        DnsEndPoint endpoint,
        IReadOnlyList<IPAddress> checkedAddresses,
        Func<string, int, CancellationToken, ValueTask<Stream>> connect,
        CancellationToken cancellationToken)
    {
        Exception? lastError = null;
        foreach (IPAddress address in checkedAddresses)
        {
            try
            {
                return await connect(address.ToString(), endpoint.Port, cancellationToken);
            }
            catch (Exception exception) when (exception is SocketException or IOException)
            {
                lastError = exception;
            }
        }

        throw new HttpRequestException("Could not connect to a checked address.", lastError);
    }

    private static async ValueTask<Stream> ConnectSocketAsync(string checkedAddress, int port, CancellationToken cancellationToken)
    {
        IPAddress address = IPAddress.Parse(checkedAddress);
        var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(new IPEndPoint(address, port), cancellationToken);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static (HashSet<string> Hosts, HashSet<string> Addresses) FleetNodeDestinations(FleetConfig config)
    {
        var hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var addresses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (FleetNodeConfig node in config.Nodes)
        {
            if (!Uri.TryCreate(node.Url, UriKind.Absolute, out Uri? uri))
            {
                continue;
            }

            string host = WebFetchHosts.CanonicalHost(uri.IdnHost);
            hosts.Add(host);
            if (IPAddress.TryParse(host, out IPAddress? address))
            {
                addresses.Add(WebFetchHosts.CanonicalHost(address.ToString()));
            }
        }

        return (hosts, addresses);
    }
}
