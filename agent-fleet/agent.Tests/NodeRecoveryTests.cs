using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

/// <summary>What the background health check works out about a machine that is down, and what it does to reach it again.</summary>
[Collection(JunieEnvironment.Collection)]
public sealed class NodeRecoveryTests : IDisposable
{
    private static readonly IPAddress First = IPAddress.Parse("192.0.2.10");
    private static readonly IPAddress Second = IPAddress.Parse("192.0.2.11");

    private readonly ScratchFolder _directory = new("fleet-recovery-", ScratchTeardown.Tolerant);
    private readonly ManualClock _clock = new();

    public void Dispose() => _directory.Dispose();

    // A network where each test says what the name resolves to, what each port does and whether pings are answered.
    private sealed class FakeNetwork : INetworkChecks
    {
        public IPAddress[] Addresses { get; set; } = [First];
        public Dictionary<int, ConnectOutcome> Ports { get; } = [];
        public bool Pings { get; set; }
        public int Lookups { get; private set; }

        public Task<IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken)
        {
            Lookups++;
            return Task.FromResult(Addresses);
        }

        public Task<ConnectOutcome> ConnectAsync(IPAddress address, int port, CancellationToken cancellationToken) =>
            Task.FromResult(Ports.GetValueOrDefault(port, ConnectOutcome.NoAnswer));

        public Task<bool> PingAsync(IPAddress address, CancellationToken cancellationToken) => Task.FromResult(Pings);

        public string? SourceAddress(IPAddress target, int port) => "192.0.2.1";
    }

    private sealed record Rig(FleetHealthMonitor Monitor, NodeRecovery Recovery, FleetNodeDefinition Node, MachineConnector Connector)
    {
        public async Task<NodeDiagnosis?> CheckAsync()
        {
            NodeHealthSnapshot snapshot = await Monitor.GetNodeAsync("worker", forceProbe: true);
            await Recovery.AfterProbeAsync(Node, snapshot, CancellationToken.None);
            return Monitor.TryGetDiagnosis("worker", out NodeDiagnosis? diagnosis) ? diagnosis : null;
        }
    }

    private Rig NewRig(INetworkChecks network, Func<HttpRequestMessage, HttpResponseMessage> reply, MachineConnector? connector = null,
        string workerUrl = "http://worker.example.test:11434/v1", string? workerApi = null)
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["FLEET_CONFIG_PATH"] = Path.Combine(_directory, "fleet.config.json") })
            .Build();
        FleetConfigStore store = new(configuration);
        store.Save(store.Current with
        {
            Nodes =
            [
                new FleetNodeConfig("hub", "http://127.0.0.1:11434/v1", "m", "", "heavy", Fallback: true),
                new FleetNodeConfig("worker", workerUrl, "m", "", "standard", Api: workerApi)
            ]
        });
        FleetOptions options = FleetOptions.Load(configuration, store);
        IHttpClientFactory clients = TestHttpClientFactory.Shared(new ReplyHandler(reply));
        connector ??= new MachineConnector();
        var monitor = new FleetHealthMonitor(options, clients, time: _clock);
        var recovery = new NodeRecovery(monitor, clients, network, connector, NullLogger<NodeRecovery>.Instance, _clock);
        return new Rig(monitor, recovery, options.GetNode("worker"), connector);
    }

    private static HttpResponseMessage NoConnection(HttpRequestMessage request) => throw new HttpRequestException("no connection");

    [Fact]
    public async Task A_name_that_does_not_resolve_is_reported_as_such()
    {
        Rig rig = NewRig(new FakeNetwork { Addresses = [] }, NoConnection);

        NodeDiagnosis? diagnosis = await rig.CheckAsync();

        Assert.Equal(NodeCause.NameNotResolved, diagnosis?.Cause);
    }

    [Fact]
    public async Task A_machine_that_answers_nothing_at_all_is_unreachable()
    {
        Rig rig = NewRig(new FakeNetwork(), NoConnection);

        NodeDiagnosis? diagnosis = await rig.CheckAsync();

        Assert.Equal(NodeCause.HostUnreachable, diagnosis?.Cause);
    }

    [Fact]
    public async Task A_silent_model_port_on_a_machine_that_answers_points_at_its_firewall_and_names_this_hubs_address()
    {
        var network = new FakeNetwork();
        network.Ports[22] = ConnectOutcome.Accepted;
        Rig rig = NewRig(network, NoConnection);

        NodeDiagnosis? diagnosis = await rig.CheckAsync();

        Assert.Equal(NodeCause.PortBlocked, diagnosis?.Cause);
        Assert.Contains("192.0.2.1", diagnosis!.Detail);
        Assert.Contains("11434", diagnosis.Detail);
    }

    [Fact]
    public async Task A_refused_model_port_means_the_model_server_is_not_listening()
    {
        var network = new FakeNetwork();
        network.Ports[11434] = ConnectOutcome.Refused;
        Rig rig = NewRig(network, NoConnection);

        NodeDiagnosis? diagnosis = await rig.CheckAsync();

        Assert.Equal(NodeCause.PortClosed, diagnosis?.Cause);
    }

    [Fact]
    public async Task An_open_port_with_failing_requests_means_the_model_server_is_not_answering()
    {
        var network = new FakeNetwork();
        network.Ports[11434] = ConnectOutcome.Accepted;
        Rig rig = NewRig(network, NoConnection);

        NodeDiagnosis? diagnosis = await rig.CheckAsync();

        Assert.Equal(NodeCause.ServerNotAnswering, diagnosis?.Cause);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task A_server_that_wants_credentials_is_reported_as_an_authentication_problem(HttpStatusCode status)
    {
        Rig rig = NewRig(new FakeNetwork(), _ => new HttpResponseMessage(status));

        NodeDiagnosis? diagnosis = await rig.CheckAsync();

        Assert.Equal(NodeCause.Authentication, diagnosis?.Cause);
    }

    [Fact]
    public async Task A_junie_server_that_refuses_its_key_is_told_how_to_be_given_one()
    {
        using var environment = new JunieEnvironment();
        Rig rig = NewRig(new FakeNetwork(), _ => new HttpResponseMessage(HttpStatusCode.Unauthorized),
            workerUrl: "http://worker.example.test:19239/v1", workerApi: "junie");

        NodeDiagnosis? diagnosis = await rig.CheckAsync();

        Assert.Equal(NodeCause.Authentication, diagnosis?.Cause);
        Assert.Contains("FLEET_JUNIE_API_KEY", diagnosis!.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("which the fleet does not send", diagnosis.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_key_goes_with_the_request_when_another_address_of_a_junie_machine_is_asked()
    {
        using var environment = new JunieEnvironment();
        environment.UseKey("test-key");
        var connector = new MachineConnector();
        var network = new FakeNetwork { Addresses = [First, Second] };
        // The name leads to the first address, which does not answer. The second one answers a request that carries the key.
        HttpResponseMessage Reply(HttpRequestMessage request)
        {
            bool secondPreferred = connector.Order("worker.example.test", 19239, [First, Second])[0].Equals(Second);
            if (request.RequestUri!.Host != Second.ToString() && !secondPreferred)
            {
                return NoConnection(request);
            }

            return request.Headers.Authorization?.ToString() == "Bearer test-key"
                ? TestDoubles.JsonReply("{\"data\":[{\"id\":\"m\"}]}")
                : new HttpResponseMessage(HttpStatusCode.Unauthorized);
        }

        Rig rig = NewRig(network, Reply, connector, "http://worker.example.test:19239/v1", "junie");

        NodeDiagnosis? diagnosis = await rig.CheckAsync();

        Assert.Null(diagnosis);
        Assert.True(rig.Monitor.TryGetCachedNode("worker", out NodeHealthSnapshot? snapshot));
        Assert.True(snapshot.Ready);
    }

    [Fact]
    public async Task A_missing_model_is_reported_by_name()
    {
        Rig rig = NewRig(new FakeNetwork(), request => HealthyNodeHandler.Reply(request, "other:latest"));

        NodeDiagnosis? diagnosis = await rig.CheckAsync();

        Assert.Equal(NodeCause.ModelMissing, diagnosis?.Cause);
        Assert.Contains("m", diagnosis!.Detail);
    }

    [Fact]
    public async Task The_diagnosis_keeps_when_the_machine_went_down_and_records_each_new_attempt()
    {
        Rig rig = NewRig(new FakeNetwork(), NoConnection);
        NodeDiagnosis first = (await rig.CheckAsync())!;

        _clock.Advance(TimeSpan.FromMinutes(3));
        NodeDiagnosis second = (await rig.CheckAsync())!;

        Assert.Equal(first.SinceUtc, second.SinceUtc);
        Assert.Equal(first.LastAttemptUtc + TimeSpan.FromMinutes(3), second.LastAttemptUtc);
        Assert.NotEmpty(second.LastAttempt);
    }

    [Fact]
    public async Task The_diagnosis_is_dropped_once_the_machine_answers_again()
    {
        bool down = true;
        Rig rig = NewRig(new FakeNetwork(), request => down ? NoConnection(request) : HealthyNodeHandler.Reply(request));
        Assert.NotNull(await rig.CheckAsync());

        down = false;

        Assert.Null(await rig.CheckAsync());
    }

    [Fact]
    public async Task Another_address_of_the_machine_that_answers_is_used_and_the_machine_comes_back()
    {
        var connector = new MachineConnector();
        var network = new FakeNetwork { Addresses = [First, Second] };
        // The name leads to the first address, which does not answer, until the second one is preferred.
        HttpResponseMessage Reply(HttpRequestMessage request)
        {
            bool secondPreferred = connector.Order("worker.example.test", 11434, [First, Second])[0].Equals(Second);
            bool reachesSecond = request.RequestUri!.Host == Second.ToString() || secondPreferred;
            return reachesSecond ? HealthyNodeHandler.Reply(request) : NoConnection(request);
        }

        Rig rig = NewRig(network, Reply, connector);

        NodeDiagnosis? diagnosis = await rig.CheckAsync();

        Assert.Null(diagnosis);
        Assert.True(rig.Monitor.TryGetCachedNode("worker", out NodeHealthSnapshot? snapshot));
        Assert.True(snapshot.Ready);
    }

    [Fact]
    public async Task A_machine_failing_the_same_way_is_not_looked_into_again_until_the_wait_is_over()
    {
        var network = new FakeNetwork();
        Rig rig = NewRig(network, NoConnection);

        NodeDiagnosis? first = await rig.CheckAsync();
        _clock.Advance(TimeSpan.FromSeconds(10));
        NodeDiagnosis? second = await rig.CheckAsync();

        Assert.Equal(1, network.Lookups);
        Assert.Equal(first, second);

        _clock.Advance(TimeSpan.FromSeconds(40));
        NodeDiagnosis? third = await rig.CheckAsync();

        Assert.Equal(2, network.Lookups);
        Assert.Equal(first!.SinceUtc, third!.SinceUtc);
        Assert.True(third.LastAttemptUtc > first.LastAttemptUtc);
    }

    private static readonly IPAddress Third = IPAddress.Parse("192.0.2.12");

    // The addresses asked for themselves, which is what the look over the other addresses does.
    private static Func<HttpRequestMessage, HttpResponseMessage> Recording(List<string> asked, Func<HttpRequestMessage, HttpResponseMessage> reply) =>
        request =>
        {
            if (IPAddress.TryParse(request.RequestUri!.Host, out _)) asked.Add(request.RequestUri.Host);
            return reply(request);
        };

    [Fact]
    public async Task Other_addresses_are_asked_between_diagnoses_at_most_every_fifteen_seconds_and_not_the_preferred_one()
    {
        var asked = new List<string>();
        var connector = new MachineConnector();
        connector.Prefer("worker.example.test", 11434, Second);
        Rig rig = NewRig(new FakeNetwork { Addresses = [First, Second, Third] }, Recording(asked, NoConnection), connector);
        await rig.CheckAsync();
        asked.Clear();

        _clock.Advance(TimeSpan.FromSeconds(10));
        await rig.CheckAsync();
        Assert.Equal([First.ToString(), Third.ToString()], asked);

        _clock.Advance(TimeSpan.FromSeconds(10));
        await rig.CheckAsync();
        Assert.Equal(2, asked.Count);

        _clock.Advance(TimeSpan.FromSeconds(10));
        await rig.CheckAsync();
        Assert.Equal(4, asked.Count);
    }

    [Fact]
    public async Task Without_a_preferred_address_the_first_in_order_is_the_one_left_out_when_the_others_are_asked()
    {
        var asked = new List<string>();
        Rig rig = NewRig(new FakeNetwork { Addresses = [First, Second, Third] }, Recording(asked, NoConnection));
        await rig.CheckAsync();
        asked.Clear();

        _clock.Advance(TimeSpan.FromSeconds(10));
        await rig.CheckAsync();

        // The failed check went to the first address in order, so only the others are asked again.
        Assert.Equal([Second.ToString(), Third.ToString()], asked);
    }

    [Fact]
    public async Task With_a_preferred_address_only_the_preferred_one_is_left_out_when_the_others_are_asked()
    {
        var asked = new List<string>();
        var connector = new MachineConnector();
        connector.Prefer("worker.example.test", 11434, First);
        Rig rig = NewRig(new FakeNetwork { Addresses = [First, Second, Third] }, Recording(asked, NoConnection), connector);
        await rig.CheckAsync();
        asked.Clear();

        _clock.Advance(TimeSpan.FromSeconds(10));
        await rig.CheckAsync();

        Assert.Equal([Second.ToString(), Third.ToString()], asked);
    }

    [Fact]
    public async Task A_machine_with_one_address_asks_no_other_address_between_diagnoses()
    {
        var asked = new List<string>();
        Rig rig = NewRig(new FakeNetwork { Addresses = [First] }, Recording(asked, NoConnection));
        await rig.CheckAsync();
        asked.Clear();

        _clock.Advance(TimeSpan.FromSeconds(10));
        NodeDiagnosis? diagnosis = await rig.CheckAsync();

        Assert.Empty(asked);
        Assert.Equal(NodeCause.HostUnreachable, diagnosis?.Cause);
    }

    [Fact]
    public async Task Without_a_preferred_address_a_second_address_that_comes_up_is_used_at_the_next_check()
    {
        var connector = new MachineConnector();
        bool secondWorks = false;
        HttpResponseMessage Reply(HttpRequestMessage request) =>
            secondWorks && (request.RequestUri!.Host == Second.ToString() ||
                Second.Equals(connector.Preferred("worker.example.test", 11434)))
                ? HealthyNodeHandler.Reply(request)
                : NoConnection(request);
        Rig rig = NewRig(new FakeNetwork { Addresses = [First, Second] }, Reply, connector);
        Assert.NotNull(await rig.CheckAsync());

        secondWorks = true;
        _clock.Advance(TimeSpan.FromSeconds(10));

        Assert.Null(await rig.CheckAsync());
        Assert.Equal(Second, connector.Preferred("worker.example.test", 11434));
    }

    [Fact]
    public async Task Other_addresses_are_not_asked_when_the_server_answered_with_a_failure()
    {
        var asked = new List<string>();
        Rig rig = NewRig(new FakeNetwork { Addresses = [First, Second] },
            Recording(asked, request => request.RequestUri!.Host == "worker.example.test"
                ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
                : NoConnection(request)));
        await rig.CheckAsync();
        asked.Clear();

        _clock.Advance(TimeSpan.FromSeconds(10));
        await rig.CheckAsync();

        Assert.Empty(asked);
    }

    [Fact]
    public async Task An_address_that_starts_working_between_diagnoses_is_used_at_the_next_check()
    {
        var connector = new MachineConnector();
        bool secondWorks = false;
        HttpResponseMessage Reply(HttpRequestMessage request) =>
            secondWorks && (request.RequestUri!.Host == Second.ToString() ||
                Second.Equals(connector.Preferred("worker.example.test", 11434)))
                ? HealthyNodeHandler.Reply(request)
                : NoConnection(request);
        Rig rig = NewRig(new FakeNetwork { Addresses = [First, Second] }, Reply, connector);
        Assert.NotNull(await rig.CheckAsync());

        secondWorks = true;
        _clock.Advance(TimeSpan.FromSeconds(10));

        Assert.Null(await rig.CheckAsync());
    }

    [Fact]
    public async Task A_machine_that_comes_back_and_fails_again_is_diagnosed_afresh()
    {
        var network = new FakeNetwork();
        bool up = false;
        Rig rig = NewRig(network, request => up ? HealthyNodeHandler.Reply(request) : NoConnection(request));

        await rig.CheckAsync();
        up = true;
        Assert.Null(await rig.CheckAsync());
        up = false;
        network.Addresses = [];
        NodeDiagnosis? again = await rig.CheckAsync();

        Assert.Equal(NodeCause.NameNotResolved, again?.Cause);
    }
}
