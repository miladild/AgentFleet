using System.Net;
using System.Text;
using Microsoft.Extensions.Configuration;
using static AgentFleet.Tests.TestDoubles;

namespace AgentFleet.Tests;

public sealed partial class PlanSecondOpinionTests : PlanTestBase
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
        FleetHealthMonitor? health = null, int roundsPerRung = 1, IPlanNotifier? notifier = null, FleetModeService? modeService = null) =>
        new PlanRunnerBuilder(Store).WithAgent(agent).WithTools(RepairTools(verify)).WithFleetOptions(options).WithHealthMonitor(health)
            .WithRoundsPerRung(roundsPerRung).WithoutDelays().WithNotifier(notifier).WithModeService(modeService).Build();

    private IConfiguration FleetConfiguration() =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["FLEET_CONFIG_PATH"] = Path.Combine(PlansDirectory, "fleet.config.json")
            })
            .Build();

    private FleetOptions OptionsWithNodes(params FleetNodeConfig[] nodes)
    {
        IConfiguration configuration = FleetConfiguration();
        var configStore = new FleetConfigStore(configuration);
        configStore.Save(configStore.Current with { Nodes = nodes });
        return FleetOptions.Load(configuration, configStore);
    }

    private FleetModeService ModeService(FleetMode mode)
    {
        var service = new FleetModeService(new FleetConfigStore(FleetConfiguration()));
        service.SetMode(mode);
        return service;
    }

    private static FleetNodeConfig HubNode() => new("hub", "http://hub.example.test/v1", "m", "hub", "heavy", Fallback: true);

    private static FleetNodeConfig WorkerNode(string name, string tier = "standard") =>
        new(name, $"http://{name}.example.test/v1", "m", "worker", tier);

    // Probe and chat requests both get a successful answer.
    private static HttpResponseMessage HealthyReply(HttpRequestMessage request)
    {
        string body = request.Method == HttpMethod.Post
            ? "{\"choices\":[{\"message\":{\"content\":\"OK\"},\"finish_reason\":\"stop\"}]}"
            : "{\"models\":[{\"name\":\"m:latest\"}]}";
        var content = new StringContent(body, Encoding.UTF8);
        content.Headers.ContentType = new("application/json");
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    private sealed class HealthyNodeFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new HealthyNodeHandler()) { Timeout = Timeout.InfiniteTimeSpan };
    }

    private sealed class HealthyNodeHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(HealthyReply(request));
    }

    // Every machine answers its probe except the hosts named, whose probes fail the way an unreachable machine's do.
    private sealed class SomeNodesDownFactory(params string[] downHosts) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new SomeNodesDownHandler(downHosts)) { Timeout = Timeout.InfiniteTimeSpan };
    }

    private sealed class SomeNodesDownHandler(string[] downHosts) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (downHosts.Contains(request.RequestUri!.Host, StringComparer.OrdinalIgnoreCase))
            {
                return Task.FromException<HttpResponseMessage>(new HttpRequestException("connection refused"));
            }

            return Task.FromResult(HealthyReply(request));
        }
    }

    private (FleetOptions Options, FleetHealthMonitor Health) HubFleet()
    {
        FleetOptions options = OptionsWithNodes(HubNode(), WorkerNode("worker-a"));
        return (options, new FleetHealthMonitor(options, new HealthyNodeFactory()));
    }

    private PlanRecord CreateOneStepPlan(string fileName, string scope)
    {
        string filePath = Path.Combine(ProjectDirectory, fileName);
        File.WriteAllText(filePath, "initial");

        var step = new PlanStepInput("review me", $"Write to {fileName}", [fileName], "check", "standard");
        PlanRecord plan = Store.Create(new PlanDraft("Plan", "goal", ProjectDirectory, ["a"], ["q?"], ["r"], null, null, [step], scope));
        return Store.SelectMachine(plan.Id, 1, "worker-a", out _)!;
    }

    private void ApproveForReview(PlanRecord plan, string recoveryScope) =>
        Store.Approve(plan.Id, recoveryScope: recoveryScope, autoRetries: 0, review: PlanSecondOpinion.Auto);

    // The work a fake step agent does in these tests: it writes test.txt with the given content.
    private Task<string> WriteTestFile(string content)
    {
        File.WriteAllText(Path.Combine(ProjectDirectory, "test.txt"), content);
        return Task.FromResult("Done.");
    }

    private FakeStepAgent WritingAgent(string content) => new((_, _, _) => WriteTestFile(content));

    private FakeStepAgent ReviewedAgent(string content, Func<FakeAuditCall, StepAgentReply> auditor) =>
        new((_, _, _) => WriteTestFile(content)) { Auditor = auditor };
}
