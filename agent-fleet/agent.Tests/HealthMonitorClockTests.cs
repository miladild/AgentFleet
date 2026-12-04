using System.Net;
using System.Text;
using Microsoft.Extensions.Configuration;

namespace AgentFleet.Tests;

/// <summary>
/// The health monitor's cache and cool-down are judged against the clock it is given, so these tests move a manual clock
/// instead of waiting in real time.
/// </summary>
public sealed class HealthMonitorClockTests : IDisposable
{
    private static readonly TimeSpan CacheWindow = TimeSpan.FromSeconds(30);

    private readonly ScratchFolder _directory = new("fleet-clock-", ScratchTeardown.Tolerant);
    private readonly ManualClock _clock = new();
    private int _tagsProbes;

    public void Dispose() => _directory.Dispose();

    // Answers the model list and the inference question as a healthy machine would, and counts each model list request,
    // which is the first thing every probe asks.
    private sealed class CountingMachine(Action onTagsRequest) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Post)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"choices\":[{\"message\":{\"content\":\"OK\"},\"finish_reason\":\"stop\"}]}", Encoding.UTF8, "application/json")
                });
            }

            if (request.RequestUri!.AbsolutePath == "/api/tags")
            {
                onTagsRequest();
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"models\":[{\"name\":\"m:latest\"}]}", Encoding.UTF8, "application/json")
            });
        }
    }

    private (FleetHealthMonitor Monitor, FleetOptions Options) NewMonitor()
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["FLEET_CONFIG_PATH"] = Path.Combine(_directory, "fleet.config.json"),
                ["FLEET_HEALTH_CACHE_SECONDS"] = ((int)CacheWindow.TotalSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture)
            })
            .Build();
        FleetConfigStore store = new(configuration);
        store.Save(store.Current with
        {
            Nodes = [new FleetNodeConfig("hub", "http://127.0.0.1:11434/v1", "m", "", "heavy", Fallback: true)]
        });
        FleetOptions options = FleetOptions.Load(configuration, store);
        var handler = new CountingMachine(() => _tagsProbes++);
        return (new FleetHealthMonitor(options, TestHttpClientFactory.Shared(handler), time: _clock), options);
    }

    [Fact]
    public async Task A_healthy_answer_is_reused_inside_the_cache_window_and_probed_again_after_it()
    {
        (FleetHealthMonitor monitor, FleetOptions options) = NewMonitor();
        Assert.Equal(CacheWindow, options.HealthCacheDuration);

        NodeHealthSnapshot first = await monitor.GetNodeAsync("hub");
        Assert.True(first.Ready);
        Assert.Equal(1, _tagsProbes);

        _clock.Advance(CacheWindow - TimeSpan.FromSeconds(1));
        NodeHealthSnapshot reused = await monitor.GetNodeAsync("hub");
        Assert.Equal(first.CheckedAtUtc, reused.CheckedAtUtc);
        Assert.Equal(1, _tagsProbes);

        _clock.Advance(TimeSpan.FromSeconds(2));
        NodeHealthSnapshot probedAgain = await monitor.GetNodeAsync("hub");
        Assert.True(probedAgain.Ready);
        Assert.True(probedAgain.CheckedAtUtc > first.CheckedAtUtc);
        Assert.Equal(2, _tagsProbes);
    }

    [Fact]
    public async Task A_failed_machine_rests_in_its_cool_down_until_the_time_passes_and_is_then_probed_again()
    {
        (FleetHealthMonitor monitor, _) = NewMonitor();
        Assert.True((await monitor.GetNodeAsync("hub")).Ready);
        Assert.Equal(1, _tagsProbes);

        monitor.CoolDown("hub", "request_failed", TimeSpan.FromMinutes(1));

        NodeHealthSnapshot resting = await monitor.GetNodeAsync("hub", forceProbe: true);
        Assert.False(resting.Ready);
        Assert.Equal("request_failed", resting.Failure);
        Assert.Equal(1, _tagsProbes);

        _clock.Advance(TimeSpan.FromSeconds(59));
        NodeHealthSnapshot stillResting = await monitor.GetNodeAsync("hub");
        Assert.False(stillResting.Ready);
        Assert.Equal("request_failed", stillResting.Failure);
        Assert.Equal(1, _tagsProbes);

        _clock.Advance(TimeSpan.FromSeconds(1));
        NodeHealthSnapshot afterRest = await monitor.GetNodeAsync("hub");
        Assert.True(afterRest.Ready);
        Assert.Null(afterRest.Failure);
        Assert.Equal(2, _tagsProbes);
    }
}
