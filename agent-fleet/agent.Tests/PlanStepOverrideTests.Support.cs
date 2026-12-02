using System.Text;
using Microsoft.Extensions.Configuration;
using System.Net;
using static AgentFleet.Tests.TestDoubles;

namespace AgentFleet.Tests;

public sealed partial class PlanStepOverrideTests : PlanTestBase
{
    private string ProjectDirectory
    {
        get
        {
            string directory = Path.Combine(PlansDirectory, "project");
            Directory.CreateDirectory(directory);
            return directory;
        }
    }

    private static string Fail(string _) => "Exit code: 1\n--- stdout ---\nerror";

    private PlanTools RepairTools(Func<string, string> verify)
    {
        string project = ProjectDirectory;
        return new PlanTools(Store, Valid, (command, _, _) => Task.FromResult(command switch
        {
            "git rev-parse --show-toplevel" => $"Exit code: 0\n--- stdout ---\n{project}",
            "git rev-parse HEAD" => "Exit code: 0\n--- stdout ---\nabc123",
            _ when command.Contains("--untracked-files=all", StringComparison.Ordinal) =>
                "Exit code: 0\n--- stdout ---\n" + string.Join("\n",
                    Directory.GetFiles(project, "*", SearchOption.AllDirectories)
                        .Select(file => "?? " + Path.GetRelativePath(project, file).Replace('\\', '/'))),
            _ when command.StartsWith("git ", StringComparison.Ordinal) => "Exit code: 0\n--- stdout ---\n",
            _ => verify(command)
        }));
    }

    private PlanRunner RepairRunner(FakeStepAgent agent, Func<string, string> verify, FleetOptions? options = null,
        FleetHealthMonitor? health = null, int roundsPerRung = 1, IPlanNotifier? notifier = null) =>
        new PlanRunnerBuilder(Store).WithAgent(agent).WithTools(RepairTools(verify)).WithFleetOptions(options).WithHealthMonitor(health)
            .WithRoundsPerRung(roundsPerRung).WithoutDelays().WithNotifier(notifier).Build();

    private FleetOptions OptionsWithNodes(params FleetNodeConfig[] nodes)
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["FLEET_CONFIG_PATH"] = Path.Combine(PlansDirectory, "fleet.config.json")
            })
            .Build();
        var configStore = new FleetConfigStore(configuration);
        configStore.Save(configStore.Current with { Nodes = nodes });
        return FleetOptions.Load(configuration, configStore);
    }

    private sealed class HealthyNodeFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new HealthyNodeHandler()) { Timeout = Timeout.InfiniteTimeSpan };
    }

    private sealed class HealthyNodeHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string body = request.Method == HttpMethod.Post
                ? "{\"choices\":[{\"message\":{\"content\":\"OK\"},\"finish_reason\":\"stop\"}]}"
                : "{\"models\":[{\"name\":\"m:latest\"}]}";
            var content = new StringContent(body, Encoding.UTF8);
            content.Headers.ContentType = new("application/json");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }

    private (FleetOptions Options, FleetHealthMonitor Health) HubFleet()
    {
        FleetNodeConfig hub = new("hub", "http://hub.example.test/v1", "m", "hub", "heavy", Fallback: true);
        FleetNodeConfig workerA = new("worker-a", "http://worker-a.example.test/v1", "m", "worker", "standard");
        FleetOptions options = OptionsWithNodes(hub, workerA);
        return (options, new FleetHealthMonitor(options, new HealthyNodeFactory()));
    }
}
