using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

/// <summary>The background health check keeps checking every machine, whatever another one is doing.</summary>
public sealed class HealthBackgroundServiceTests : IDisposable
{
    private readonly ScratchFolder _directory = new("fleet-background-", ScratchTeardown.Tolerant);

    public void Dispose() => _directory.Dispose();

    // A machine whose question is never answered, as a model server that hangs while loading does.
    private sealed class HangingHandler : HttpMessageHandler
    {
        private int _healthyChecks;

        public int HealthyChecks => Volatile.Read(ref _healthyChecks);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            bool hanging = request.RequestUri!.Host == "stuck.example.test";
            if (hanging && request.Method == HttpMethod.Post)
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }

            if (!hanging && request.RequestUri.AbsolutePath == "/api/tags")
            {
                Interlocked.Increment(ref _healthyChecks);
            }

            return HealthyNodeHandler.Reply(request);
        }
    }

    [Fact]
    public async Task A_request_gets_the_last_known_answer_while_a_slow_check_of_the_machine_is_still_running()
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["FLEET_CONFIG_PATH"] = Path.Combine(_directory, "fleet.config.json") })
            .Build();
        FleetConfigStore store = new(configuration);
        store.Save(store.Current with
        {
            Nodes = [new FleetNodeConfig("hub", "http://stuck.example.test/v1", "m", "", "heavy", Fallback: true)]
        });
        var clock = new ManualClock();
        var monitor = new FleetHealthMonitor(FleetOptions.Load(configuration, store), TestHttpClientFactory.Shared(new HangingHandler()), time: clock);
        monitor.MarkAnswered("hub");
        clock.Advance(TimeSpan.FromMinutes(10));
        using var stop = new CancellationTokenSource();
        // The forced question hangs and holds this machine's turn.
        Task<NodeHealthSnapshot> slow = monitor.GetNodeAsync("hub", stop.Token, forceProbe: true, forceInferenceProbe: true);

        NodeHealthSnapshot answer = await monitor.GetNodeAsync("hub").WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(answer.Ready);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => slow);
    }

    [Fact]
    public async Task A_machine_that_hangs_does_not_stop_the_others_from_being_checked_again()
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["FLEET_CONFIG_PATH"] = Path.Combine(_directory, "fleet.config.json"),
                ["FLEET_HEALTH_CACHE_SECONDS"] = "1"
            })
            .Build();
        FleetConfigStore store = new(configuration);
        store.Save(store.Current with
        {
            Nodes =
            [
                new FleetNodeConfig("stuck", "http://stuck.example.test/v1", "m", "", "standard"),
                new FleetNodeConfig("hub", "http://127.0.0.1:11434/v1", "m", "", "heavy", Fallback: true)
            ]
        });
        FleetOptions options = FleetOptions.Load(configuration, store);
        var handler = new HangingHandler();
        IHttpClientFactory clients = TestHttpClientFactory.Shared(handler);
        var monitor = new FleetHealthMonitor(options, clients);
        var recovery = new NodeRecovery(monitor, clients, new NetworkChecks(), new MachineConnector(), NullLogger<NodeRecovery>.Instance);
        using var service = new FleetHealthBackgroundService(monitor, options, recovery, NullLogger<FleetHealthBackgroundService>.Instance);

        await service.StartAsync(CancellationToken.None);
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            while (handler.HealthyChecks < 3)
            {
                await Task.Delay(100, deadline.Token);
            }
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }

        Assert.True(handler.HealthyChecks >= 3);
    }
}
