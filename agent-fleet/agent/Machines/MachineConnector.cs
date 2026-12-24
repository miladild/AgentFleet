using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

namespace AgentFleet;

/// <summary>
/// Opens the connections to the fleet's machines. A machine's name can resolve to several addresses, and the framework takes
/// the first one that accepts, which is often IPv6: one that accepts and then drops every request leaves the machine looking
/// down although its IPv4 address works (seen on a home network). So the addresses are tried in this order: one found to work
/// by the health check, IPv4, IPv6, and link-local IPv6 last. A lookup of a local name fails now and then although the machine is
/// up; the addresses of the last lookup that worked stand in for it for a while, so that a running step does not lose its round.
/// </summary>
internal sealed class MachineConnector
{
    // How long one address may take before the next is tried. The last address has no limit of its own: the request's applies.
    private static readonly TimeSpan PerAddressWait = TimeSpan.FromSeconds(2);

    // How long a lookup's addresses may stand in for one that fails. After that another machine may have taken the address.
    private static readonly TimeSpan KeepsAddresses = TimeSpan.FromMinutes(10);

    private readonly Func<string, CancellationToken, Task<IPAddress[]>> _resolve;
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<string, (IPAddress[] Addresses, long At)> _lastLookup = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<(string Host, int Port), IPAddress> _preferred = new();

    /// <summary>Creates a connector that resolves names with the given function, the system's DNS by default.</summary>
    public MachineConnector(Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null, TimeProvider? time = null)
    {
        _resolve = resolve ?? Dns.GetHostAddressesAsync;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>The connector every client of the running backend uses, so that what the health check learns applies to real requests.</summary>
    public static MachineConnector Shared { get; } = new();

    /// <summary>The addresses of a machine in the order they are tried.</summary>
    public IReadOnlyList<IPAddress> Order(string host, int port, IEnumerable<IPAddress> resolved)
    {
        _preferred.TryGetValue((host, port), out IPAddress? preferred);
        return [.. resolved.OrderBy(address => address.Equals(preferred) ? 0 : Rank(address))];
    }

    /// <summary>The address set to be tried first for the machine's host and port, or null when none was.</summary>
    public IPAddress? Preferred(string host, int port) => _preferred.GetValueOrDefault((host, port));

    /// <summary>Tries this address first from now on for the machine's host and port.</summary>
    public void Prefer(string host, int port, IPAddress address) => _preferred[(host, port)] = address;

    /// <summary>
    /// The first of the machine's addresses that accepts a connection, tried in the order above, or null when none does. For an SSH
    /// client, which takes only the first address of a name: that can be an IPv6 one that never answers, and the sign-in would then
    /// wait for its whole time limit and fail. The host key is pinned, so signing in to an address instead of the name is safe.
    /// </summary>
    public async Task<IPAddress?> FirstAnsweringAddressAsync(string host, int port, CancellationToken cancellationToken)
    {
        IPAddress[] resolved;
        try
        {
            resolved = await ResolveAsync(host, cancellationToken);
        }
        catch (SocketException)
        {
            return null;
        }

        foreach (IPAddress address in Order(host, port, resolved))
        {
            using var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            attempt.CancelAfter(PerAddressWait);
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, port), attempt.Token);
                return address;
            }
            catch (Exception exception) when (exception is SocketException || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
            {
                // Try the next address.
            }
        }

        return null;
    }

    /// <summary>
    /// Whether any address of the machine accepts a connection on this port. All are tried at the same time, so a machine that drops
    /// them costs one wait. A server that is only busy still accepts: the system does that for it.
    /// </summary>
    public async Task<bool> AcceptsConnectionAsync(string host, int port, CancellationToken cancellationToken)
    {
        IPAddress[] resolved;
        try
        {
            resolved = await ResolveAsync(host, cancellationToken);
        }
        catch (SocketException)
        {
            return false;
        }

        bool[] accepted = await Task.WhenAll(resolved.Select(async address =>
        {
            using var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            attempt.CancelAfter(PerAddressWait);
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, port), attempt.Token);
                return true;
            }
            catch (Exception exception) when (exception is SocketException || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
            {
                return false;
            }
        }));
        return accepted.Contains(true);
    }

    /// <summary>A handler for an HTTP client that connects in the order above. Connections are renewed, so a changed address is picked up.</summary>
    public SocketsHttpHandler CreateHandler(bool allowAutoRedirect = true) => new()
    {
        AllowAutoRedirect = allowAutoRedirect,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        ConnectCallback = ConnectAsync
    };

    private static int Rank(IPAddress address) =>
        address.AddressFamily == AddressFamily.InterNetwork ? 1 : address.IsIPv6LinkLocal ? 3 : 2;

    private async Task<IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken)
    {
        if (IPAddress.TryParse(host, out IPAddress? literal))
        {
            return [literal];
        }

        try
        {
            IPAddress[] addresses = await _resolve(host, cancellationToken);
            _lastLookup[host] = (addresses, _time.GetTimestamp());
            return addresses;
        }
        catch (SocketException) when (_lastLookup.TryGetValue(host, out var last) && _time.GetElapsedTime(last.At) < KeepsAddresses)
        {
            return last.Addresses;
        }
    }

    private async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        (string host, int port) = (context.DnsEndPoint.Host, context.DnsEndPoint.Port);
        IPAddress[] resolved = await ResolveAsync(host, cancellationToken);
        IReadOnlyList<IPAddress> addresses = Order(host, port, resolved);

        for (int index = 0; index < addresses.Count; index++)
        {
            bool last = index == addresses.Count - 1;
            var socket = new Socket(addresses[index].AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            if (!last)
            {
                attempt.CancelAfter(PerAddressWait);
            }

            try
            {
                await socket.ConnectAsync(new IPEndPoint(addresses[index], port), attempt.Token);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception exception)
            {
                socket.Dispose();
                if (last || cancellationToken.IsCancellationRequested || exception is not (SocketException or OperationCanceledException))
                {
                    throw;
                }
            }
        }

        throw new SocketException((int)SocketError.HostNotFound);
    }
}
