using System.Net;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

// Shared setup and helpers of the plan runner tests. The tests themselves live in one sealed class per area (PlanRunnerTests*),
// because xUnit runs the tests of one class one after another and separate classes in parallel.
public abstract partial class PlanRunnerTestBase : PlanTestBase
{
    internal static readonly IDiagramValidator Valid = TestDoubles.Valid;

    internal PlanRunner Runner(IStepAgent agent, Func<string, string> verify, TimeSpan? timeout = null, ISleepGuard? sleepGuard = null,
        Func<int, TimeSpan>? transientDelay = null, Func<TimeSpan, CancellationToken, Task>? delayAsync = null,
        IWorkerWorkspaceManager? workerWorkspaces = null, Func<DateTimeOffset>? utcNow = null, IPlanNotifier? notifier = null,
        FleetOptions? fleetOptions = null, FleetHealthMonitor? healthMonitor = null, TimeSpan? stallLimit = null, TimeSpan? stallGrace = null) =>
        new PlanRunnerBuilder(Store).WithAgent(agent).WithChecks(verify).WithAttemptTimeout(timeout).WithStallLimit(stallLimit).WithStallGrace(stallGrace)
            .WithTransientDelay(transientDelay ?? (_ => TimeSpan.Zero)).WithSleepGuard(sleepGuard).WithFleetOptions(fleetOptions)
            .WithHealthMonitor(healthMonitor).WithWorkers(workerWorkspaces).WithDelayAsync(delayAsync ?? ((_, _) => Task.CompletedTask))
            .WithUtcNow(utcNow).WithNotifier(notifier).Build();

    internal static readonly Func<string, string> Pass = TestDoubles.Pass;

    internal static string Fail(string _) => TestDoubles.FailCompile(_);

    internal PlanRecord ApprovedPlan(params PlanStepInput[] steps) => Store.Approve(NewPlan(steps).Id, autoRetries: 0)!;

    internal PlanRecord InterruptedWorkerPlan(out WorkerWorkspaceBaseline baseline, string verify = "dotnet build")
    {
        PlanRecord plan = NewPlan(new PlanStepInput("recover worker work", "detail", ["a.cs"], verify, "standard", RetrySafe: true));
        plan = Store.SelectMachine(plan.Id, 1, "worker-a", out string? selectionError)!;
        Assert.Null(selectionError);
        plan = Store.Approve(plan.Id, autoRetries: 0)!;
        Store.Update(plan.Id, current => current with
        {
            Status = PlanStatus.Running,
            Steps = current.Steps.Select(step => step with { Status = StepStatus.Running, Attempts = 1 }).ToList()
        });
        baseline = new WorkerWorkspaceBaseline("worker-a", new Dictionary<string, string> { ["a.cs"] = "baseline" });
        Store.SaveWorkerBaseline(plan.Id, 1, 1, baseline.Machine, baseline.Files);
        Store.AddEvent(plan.Id,
            RunEvents.ForStep(1, 1, "standard", RunEventKind.AttemptStarted, "Interrupted attempt.")
                with { Node = "worker-a", ModelNode = "worker-a", WorkspaceNode = "worker-a" });
        Store.AddEvent(plan.Id,
            RunEvents.ForStep(1, 1, "standard", RunEventKind.WorkspaceStaged, "Staged the project.")
                with { Node = "worker-a", ModelNode = "worker-a", WorkspaceNode = "worker-a" });
        return Store.Get(plan.Id)!;
    }


    internal FleetOptions OptionsWithNodes(params FleetNodeConfig[] nodes)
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

    internal (PlanRecord Plan, FleetOptions Options, FleetHealthMonitor Health, string Project) NewWorkerSyncPlan()
    {
        string project = ScratchPaths.Unique("fleet-sync-test-");
        Directory.CreateDirectory(project);
        File.WriteAllText(Path.Combine(project, "a.cs"), "class Sample { }\n");
        var worker = new FleetNodeConfig("worker-a", "http://worker.example.test/v1", "m", "worker", "standard",
            Workspace: new FleetWorkerWorkspaceConfig("worker.example.test", "worker", "C:/fleet-test/worker-key.pem",
                "SHA256:synthetic-host-key", "/tmp/fleet-test/workspaces", "linux"));
        FleetOptions options = OptionsWithNodes(worker);
        var health = new FleetHealthMonitor(options, TestHttpClientFactory.Healthy());
        PlanRecord plan = NewPlan(Step("sync worker edits", tier: "standard"));
        plan = Store.Update(plan.Id, current => current with { WorkingDirectory = project })!;
        plan = Store.SelectMachine(plan.Id, 1, "worker-a", out string? selectionError)!;
        Assert.Null(selectionError);
        plan = Store.Approve(plan.Id, autoRetries: 0)!;
        return (plan, options, health, project);
    }

    internal sealed class CountingSleepGuard : ISleepGuard
    {
        public int Held { get; private set; }

        public int Released { get; private set; }

        public IDisposable Hold(string reason)
        {
            Held++;
            return new Release(this);
        }

        private sealed class Release(CountingSleepGuard owner) : IDisposable
        {
            public void Dispose() => owner.Released++;
        }
    }
}
