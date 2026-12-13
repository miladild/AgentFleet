using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace AgentFleet;

/// <summary>What happened when a connection to a port was tried.</summary>
internal enum ConnectOutcome
{
    /// <summary>Something accepted the connection.</summary>
    Accepted,

    /// <summary>The machine answered that nothing listens there.</summary>
    Refused,

    /// <summary>Nothing came back: the machine is away, or a firewall dropped the attempt.</summary>
    NoAnswer
}

/// <summary>The questions about the network that tell why a machine does not answer. Nothing here logs in to a machine or changes it.</summary>
internal interface INetworkChecks
{
    /// <summary>The addresses a name resolves to; empty when it does not resolve.</summary>
    Task<IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken);

    /// <summary>Tries a TCP connection and closes it at once.</summary>
    Task<ConnectOutcome> ConnectAsync(IPAddress address, int port, CancellationToken cancellationToken);

    /// <summary>True when the machine answers a ping.</summary>
    Task<bool> PingAsync(IPAddress address, CancellationToken cancellationToken);

    /// <summary>The address of this computer that the machine sees, or null for the computer itself or when there is no route.</summary>
    string? SourceAddress(IPAddress target, int port);
}

/// <summary>The network checks against the real network, each with a short time limit.</summary>
internal sealed class NetworkChecks : INetworkChecks
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(3);

    /// <inheritdoc />
    public async Task<IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken)
    {
        try
        {
            return await Dns.GetHostAddressesAsync(host, cancellationToken).WaitAsync(Wait * 2, cancellationToken);
        }
        catch (Exception exception) when (exception is SocketException or ArgumentException or TimeoutException)
        {
            return [];
        }
    }

    /// <inheritdoc />
    public async Task<ConnectOutcome> ConnectAsync(IPAddress address, int port, CancellationToken cancellationToken)
    {
        using var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(Wait);
        try
        {
            await socket.ConnectAsync(new IPEndPoint(address, port), limit.Token);
            return ConnectOutcome.Accepted;
        }
        catch (SocketException exception)
        {
            return exception.SocketErrorCode == SocketError.ConnectionRefused ? ConnectOutcome.Refused : ConnectOutcome.NoAnswer;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return ConnectOutcome.NoAnswer;
        }
    }

    /// <inheritdoc />
    public async Task<bool> PingAsync(IPAddress address, CancellationToken cancellationToken)
    {
        try
        {
            using var ping = new Ping();
            PingReply reply = await ping.SendPingAsync(address, Wait, cancellationToken: cancellationToken);
            return reply.Status == IPStatus.Success;
        }
        catch (Exception exception) when (exception is PingException or SocketException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    // A UDP "connect" sends nothing: it only makes the OS pick the route and source address it would use to reach the
    // machine, which is exactly what a firewall on the machine sees.
    /// <inheritdoc />
    public string? SourceAddress(IPAddress target, int port)
    {
        if (IPAddress.IsLoopback(target))
        {
            return null;
        }

        try
        {
            using var socket = new Socket(target.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
            socket.Connect(target, port);
            return (socket.LocalEndPoint as IPEndPoint)?.Address.ToString();
        }
        catch (Exception exception) when (exception is SocketException or ArgumentException)
        {
            return null;
        }
    }
}
