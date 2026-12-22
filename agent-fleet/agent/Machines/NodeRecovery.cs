using System.Net;
using System.Net.Sockets;

namespace AgentFleet;

/// <summary>
/// Works out why a machine that failed its health check is down, and tries to reach it again. Only this computer's own side is
/// changed: which of the machine's addresses is used. Nothing is started, stopped or reconfigured on any machine.
/// </summary>
internal sealed class NodeRecovery
{
    private readonly FleetHealthMonitor _monitor;
    private readonly IHttpClientFactory _clients;
    private readonly INetworkChecks _network;
    private readonly MachineConnector _connector;
    private readonly ILogger<NodeRecovery> _logger;
    private readonly TimeProvider _time;
    private readonly TimeSpan _wait = TimeSpan.FromSeconds(3);

    // What the check said the last time each machine was diagnosed. While it says the same, the cause is not worked out again at
    // every 10-second check: looking up the name, asking each address and probing the port keeps the network busy for as long as
    // the 3-second waits add up, and a machine that is off answers the same every time.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string?> _diagnosedFailure = new(StringComparer.Ordinal);

    // Machines whose name led to more than one address when last looked at.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _severalAddresses = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>How long a diagnosis is kept while the machine keeps failing the same way, before the cause is looked into again.</summary>
    internal TimeSpan RediagnoseAfter { get; set; } = TimeSpan.FromSeconds(45);

    // When each machine's other addresses were last asked between two diagnoses.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTimeOffset> _askedOtherAddresses = new(StringComparer.Ordinal);

    // The failures that another address of the machine can cure: no connection, or no answer in time, on the check or on a real
    // request ("slow" and "request_failed" are the rests given after one). Any other failure came from a server that answered.
    private static readonly string[] ConnectionFailures = ["unreachable", "timeout", "request_failed", "slow"];

    /// <summary>The shortest time between two rounds of asking a machine's other addresses between two diagnoses.</summary>
    internal TimeSpan AskOtherAddressesEvery { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>Creates the recovery step from the monitor it records into and the ways it has of looking at the network.</summary>
    public NodeRecovery(FleetHealthMonitor monitor, IHttpClientFactory clients, INetworkChecks network, MachineConnector connector,
        ILogger<NodeRecovery> logger, TimeProvider? time = null)
    {
        _monitor = monitor;
        _clients = clients;
        _network = network;
        _connector = connector;
        _logger = logger;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Records why the machine is down after a check, or forgets the earlier reason when it is up or turned off.</summary>
    public async Task AfterProbeAsync(FleetNodeDefinition node, NodeHealthSnapshot snapshot, CancellationToken cancellationToken)
    {
        if (snapshot.Ready || snapshot.TurnedOff)
        {
            _monitor.ClearDiagnosis(node.Name);
            _diagnosedFailure.TryRemove(node.Name, out _);
            _askedOtherAddresses.TryRemove(node.Name, out _);
            return;
        }

        if (_monitor.TryGetDiagnosis(node.Name, out NodeDiagnosis? current) &&
            _diagnosedFailure.TryGetValue(node.Name, out string? failure) && failure == snapshot.Failure &&
            _time.GetUtcNow() - current.LastAttemptUtc < RediagnoseAfter)
        {
            // Finding the cause again can wait; switching to an address that works cannot.
            if (await ReachOverAnyOtherAddressAsync(node, snapshot, cancellationToken))
            {
                Recovered(node);
            }

            return;
        }

        if (await FindCauseAsync(node, snapshot, cancellationToken) is not { } found)
        {
            Recovered(node);
            return;
        }

        _diagnosedFailure[node.Name] = snapshot.Failure;
        DateTimeOffset now = _time.GetUtcNow();
        bool known = _monitor.TryGetDiagnosis(node.Name, out NodeDiagnosis? previous);
        _monitor.SetDiagnosis(node.Name, new NodeDiagnosis(found.Cause, found.Detail, known ? previous!.SinceUtc : now, now, found.Attempt));
        if (previous?.Cause != found.Cause)
        {
            _logger.LogWarning("Fleet node {NodeName} is down ({Cause}). {Detail}", node.Name, found.Cause, found.Detail);
        }
    }

    private void Recovered(FleetNodeDefinition node)
    {
        _monitor.ClearDiagnosis(node.Name);
        _diagnosedFailure.TryRemove(node.Name, out _);
        _askedOtherAddresses.TryRemove(node.Name, out _);
        _logger.LogInformation("Fleet node {NodeName} was reached again over another of its addresses.", node.Name);
    }

    private async Task<bool> ReachOverAnyOtherAddressAsync(FleetNodeDefinition node, NodeHealthSnapshot snapshot, CancellationToken cancellationToken)
    {
        if (!ConnectionFailures.Contains(snapshot.Failure) || !_severalAddresses.ContainsKey(node.Name) ||
            (_askedOtherAddresses.TryGetValue(node.Name, out DateTimeOffset asked) && _time.GetUtcNow() - asked < AskOtherAddressesEvery))
        {
            return false;
        }

        _askedOtherAddresses[node.Name] = _time.GetUtcNow();
        string host = node.OllamaRoot.DnsSafeHost;
        IPAddress[] resolved = await _network.ResolveAsync(host, cancellationToken);
        if (resolved.Length < 2)
        {
            return false;
        }

        // Left out: the preferred address, or with no preference the one every check tries first, which the next check covers anyway.
        // Every other address is still asked.
        IReadOnlyList<IPAddress> order = _connector.Order(host, node.OllamaRoot.Port, resolved);
        IPAddress tried = _connector.Preferred(host, node.OllamaRoot.Port) ?? order[0];
        IPAddress[] others = [.. order.Where(address => !address.Equals(tried))];
        return await ReachOverAnotherAddressAsync(node, others, cancellationToken);
    }

    private sealed record Finding(string Cause, string Detail, string Attempt);

    // Null when the machine answered again along the way.
    private async Task<Finding?> FindCauseAsync(FleetNodeDefinition node, NodeHealthSnapshot snapshot, CancellationToken cancellationToken)
    {
        const string AskedAgain = "Asked the model server again.";
        if (snapshot.Failure == "model_missing")
        {
            return new Finding(NodeCause.ModelMissing,
                $"The model server answers, but {node.Model} is not installed there. Download it, or pick an installed model.", AskedAgain);
        }

        if (snapshot.Failure == "unauthorized")
        {
            return new Finding(NodeCause.Authentication, NodeApi.TakesKey(node.Api)
                ? $"{NodeApi.LabelOf(node.Api)} refused the request (HTTP 401 or 403): the fleet has no key for it, or the key it sent is wrong. {NodeApi.KeyAdvice(node.Api)}"
                : "The model server refused the request (HTTP 401 or 403). It asks for credentials, which the fleet does not send.", AskedAgain);
        }

        return await FindNetworkCauseAsync(node, snapshot, cancellationToken);
    }

    private async Task<Finding?> FindNetworkCauseAsync(FleetNodeDefinition node, NodeHealthSnapshot snapshot, CancellationToken cancellationToken)
    {
        string host = node.OllamaRoot.DnsSafeHost;
        int port = node.OllamaRoot.Port;
        IPAddress[] resolved = await _network.ResolveAsync(host, cancellationToken);
        if (resolved.Length == 0)
        {
            return new Finding(NodeCause.NameNotResolved,
                $"The name {host} does not lead to an address. Check the machine's name, or put its address in the machine's settings.",
                "Looked the name up again.");
        }

        IReadOnlyList<IPAddress> addresses = _connector.Order(host, port, resolved);
        string attempt = $"Checked {host} and port {port} again.";
        if (addresses.Count > 1)
        {
            _severalAddresses[node.Name] = true;
            if (await ReachOverAnotherAddressAsync(node, addresses, cancellationToken))
            {
                return null;
            }

            attempt = $"Tried each address of {host} on port {port}; none gave a working model server.";
        }

        return await FindPortCauseAsync(node, snapshot, addresses, attempt, cancellationToken);
    }

    // Asks each address for itself; the first that answers is used from now on, and the machine is checked again.
    private async Task<bool> ReachOverAnotherAddressAsync(FleetNodeDefinition node, IReadOnlyList<IPAddress> addresses, CancellationToken cancellationToken)
    {
        // A link-local address cannot be written into a request address.
        foreach (IPAddress address in addresses.Where(address => !address.IsIPv6LinkLocal))
        {
            if (!await AnswersAtAsync(node, address, cancellationToken))
            {
                continue;
            }

            _connector.Prefer(node.OllamaRoot.DnsSafeHost, node.OllamaRoot.Port, address);
            NodeHealthSnapshot again = await _monitor.GetNodeAsync(node.Name, cancellationToken, forceProbe: true);
            return again.Ready;
        }

        return false;
    }

    private async Task<bool> AnswersAtAsync(FleetNodeDefinition node, IPAddress address, CancellationToken cancellationToken)
    {
        Uri list = node.SpeaksOpenAi ? node.ModelsEndpoint : node.TagsEndpoint;
        string host = address.AddressFamily == AddressFamily.InterNetworkV6 ? $"[{address}]" : address.ToString();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(_wait);
        try
        {
            using HttpClient client = _clients.CreateClient(FleetHealthMonitor.HttpClientName);
            // A server that asks for a key (Magnitude, Junie Local) refuses a bare list request, which would read as "not answering at
            // this address". A key read from Junie Local's own settings goes only to a loopback address (see NodeApi.KeyFor).
            using HttpRequestMessage request = NodeApi.WithKey(new HttpRequestMessage(HttpMethod.Get, new UriBuilder(list) { Host = host }.Uri), node.Api);
            using HttpResponseMessage response = await client.SendAsync(request, limit.Token);
            return response.IsSuccessStatusCode;
        }
        catch (HttpRequestException)
        {
            return false;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    private async Task<Finding> FindPortCauseAsync(FleetNodeDefinition node, NodeHealthSnapshot snapshot, IReadOnlyList<IPAddress> addresses,
        string attempt, CancellationToken cancellationToken)
    {
        int port = node.OllamaRoot.Port;
        ConnectOutcome[] outcomes = await Task.WhenAll(addresses.Select(address => _network.ConnectAsync(address, port, cancellationToken)));
        if (outcomes.Contains(ConnectOutcome.Accepted))
        {
            return new Finding(NodeCause.ServerNotAnswering,
                $"Port {port} is open, but the model server did not answer the check ({snapshot.Failure}). " +
                "It may be busy, loading or stuck; restarting it on that machine usually helps.", attempt);
        }

        if (outcomes.Contains(ConnectOutcome.Refused))
        {
            return new Finding(NodeCause.PortClosed,
                $"The machine is on, but nothing listens on port {port}. Start the model server there, and check that it accepts connections from the network.",
                attempt);
        }

        if (await IsOnAsync(node, addresses, cancellationToken))
        {
            string? source = _network.SourceAddress(addresses[0], port);
            return new Finding(NodeCause.PortBlocked,
                $"The machine is on, but port {port} gets no answer: its firewall most likely does not allow this computer's address" +
                $"{(source is null ? string.Empty : $" ({source})")}. Update that rule on the machine, or give this computer a fixed address.",
                attempt);
        }

        return new Finding(NodeCause.HostUnreachable,
            $"{node.OllamaRoot.DnsSafeHost} answers neither a ping nor a connection: it is probably off, asleep, off the network, or its address changed.",
            attempt);
    }

    // A ping, or else the remote login port (many machines ignore pings): a refusal there proves the machine is on too.
    private async Task<bool> IsOnAsync(FleetNodeDefinition node, IReadOnlyList<IPAddress> addresses, CancellationToken cancellationToken)
    {
        foreach (IPAddress address in addresses)
        {
            if (await _network.PingAsync(address, cancellationToken) ||
                await _network.ConnectAsync(address, node.Workspace?.Port ?? 22, cancellationToken) != ConnectOutcome.NoAnswer)
            {
                return true;
            }
        }

        return false;
    }
}
