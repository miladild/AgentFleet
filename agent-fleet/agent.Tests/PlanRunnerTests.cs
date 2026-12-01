using System.Net;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

public sealed partial class PlanRunnerTests : PlanTestBase
{
    private static readonly IDiagramValidator Valid = TestDoubles.Valid;

    private PlanRunner Runner(IStepAgent agent, Func<string, string> verify, TimeSpan? timeout = null, ISleepGuard? sleepGuard = null,
        Func<int, TimeSpan>? transientDelay = null, Func<TimeSpan, CancellationToken, Task>? delayAsync = null,
        IWorkerWorkspaceManager? workerWorkspaces = null, Func<DateTimeOffset>? utcNow = null, IPlanNotifier? notifier = null,
        FleetOptions? fleetOptions = null, FleetHealthMonitor? healthMonitor = null, TimeSpan? stallLimit = null, TimeSpan? stallGrace = null) =>
        new PlanRunnerBuilder(Store).WithAgent(agent).WithChecks(verify).WithAttemptTimeout(timeout).WithStallLimit(stallLimit).WithStallGrace(stallGrace)
            .WithTransientDelay(transientDelay ?? (_ => TimeSpan.Zero)).WithSleepGuard(sleepGuard).WithFleetOptions(fleetOptions)
            .WithHealthMonitor(healthMonitor).WithWorkers(workerWorkspaces).WithDelayAsync(delayAsync ?? ((_, _) => Task.CompletedTask))
            .WithUtcNow(utcNow).WithNotifier(notifier).Build();

    private static readonly Func<string, string> Pass = TestDoubles.Pass;

    private static string Fail(string _) => "Exit code: 1\n--- stdout ---\nerror CS1002: ; expected";

    private PlanRecord ApprovedPlan(params PlanStepInput[] steps) => Store.Approve(NewPlan(steps).Id, autoRetries: 0)!;

    private PlanRecord InterruptedWorkerPlan(out WorkerWorkspaceBaseline baseline, string verify = "dotnet build")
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

    private static FakeStepAgent Agent(string reply = "Done.") => new((_, _, _) => Task.FromResult(reply));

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

    private (PlanRecord Plan, FleetOptions Options, FleetHealthMonitor Health, string Project) NewWorkerSyncPlan()
    {
        string project = ScratchPaths.Unique("fleet-sync-test-");
        Directory.CreateDirectory(project);
        File.WriteAllText(Path.Combine(project, "a.cs"), "class Sample { }\n");
        var worker = new FleetNodeConfig("worker-a", "http://worker.example.test/v1", "m", "worker", "standard",
            Workspace: new FleetWorkerWorkspaceConfig("worker.example.test", "worker", "C:/fleet-test/worker-key.pem",
                "SHA256:synthetic-host-key", "/tmp/fleet-test/workspaces", "linux"));
        FleetOptions options = OptionsWithNodes(worker);
        var health = new FleetHealthMonitor(options, new HealthyNodeFactory());
        PlanRecord plan = NewPlan(Step("sync worker edits", tier: "standard"));
        plan = Store.Update(plan.Id, current => current with { WorkingDirectory = project })!;
        plan = Store.SelectMachine(plan.Id, 1, "worker-a", out string? selectionError)!;
        Assert.Null(selectionError);
        plan = Store.Approve(plan.Id, autoRetries: 0)!;
        return (plan, options, health, project);
    }

    private sealed class HealthyNodeHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string body = request.Method == HttpMethod.Post
                ? "{\"choices\":[{\"message\":{\"content\":\"OK\"},\"finish_reason\":\"stop\"}]}"
                : "{\"models\":[{\"name\":\"m:latest\"}]}";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
        }
    }

    private sealed class HealthyNodeFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new HealthyNodeHandler()) { Timeout = Timeout.InfiniteTimeSpan };
    }

    private sealed class FakeWorkerWorkspaceManager(WorkerWorkspaceRecoveryAnalysis recovery) : IWorkerWorkspaceManager
    {
        public List<string> StagedMachines { get; } = [];

        /// <summary>The plan and step each staging was given, oldest first (the plan as it was when the round started).</summary>
        public List<(PlanRecord Plan, PlanStep Step)> StagedWith { get; } = [];
        public List<FakeWorkerWorkspaceSession> Sessions { get; } = [];
        public int ResumeCalls { get; private set; }
        public bool WorkerAnswers { get; set; } = true;
        public Exception? SyncFailure { get; set; }
        public int SyncFailures { get; set; }

        /// <summary>How many syncs of each session succeed before its failures start (none by default).</summary>
        public int SyncsBeforeFailures { get; set; }

        /// <summary>The manager's methods in the order they were called, by name.</summary>
        public List<string> Methods { get; } = [];

        /// <summary>Every scratch check asked for, oldest first. The default answer is a failing check (the old code failed).</summary>
        public List<FakeScratchCall> ScratchCalls { get; } = [];

        public Func<FakeScratchCall, Task<FailFirstCheckResult>>? ScratchBehaviour { get; set; }

        /// <summary>What each session's restore of frozen test files reports as put back (none by default).</summary>
        public Func<IReadOnlyList<string>>? FrozenRestore { get; set; }

        public Task<FailFirstCheckResult> RunScratchCheckAsync(PlanRecord plan, PlanStep step, string machine, IWorkerWorkspaceSession workspace,
            IReadOnlyDictionary<string, byte[]?> overlay, string command, CancellationToken cancellationToken)
        {
            var call = new FakeScratchCall(plan.Id, step.Id, machine, workspace, new Dictionary<string, byte[]?>(overlay), command);
            Methods.Add(nameof(RunScratchCheckAsync));
            ScratchCalls.Add(call);
            return ScratchBehaviour?.Invoke(call) ?? Task.FromResult(new FailFirstCheckResult(1, "Exit code: 1", 0.1));
        }

        private FakeWorkerWorkspaceSession CreateSession(string machine)
        {
            var session = new FakeWorkerWorkspaceSession(machine)
            {
                Answers = WorkerAnswers,
                SyncFailure = SyncFailure,
                SyncFailuresRemaining = SyncFailures,
                SyncsBeforeFailures = SyncsBeforeFailures,
                RestoreFrozen = FrozenRestore
            };
            Sessions.Add(session);
            return session;
        }

        public Task<IWorkerWorkspaceSession> StageAsync(PlanRecord plan, PlanStep step, string machine, CancellationToken cancellationToken)
        {
            StagedMachines.Add(machine);
            StagedWith.Add((plan, step));
            Methods.Add(nameof(StageAsync));
            return Task.FromResult<IWorkerWorkspaceSession>(CreateSession(machine));
        }

        public Task<WorkerWorkspaceResume> ResumeInterruptedAsync(PlanRecord plan, PlanStep step,
            WorkerWorkspaceBaseline baseline, CancellationToken cancellationToken)
        {
            ResumeCalls++;
            Methods.Add(nameof(ResumeInterruptedAsync));
            return Task.FromResult(new WorkerWorkspaceResume(recovery.Safe
                ? CreateSession(baseline.Machine)
                : null, recovery));
        }
    }

    private sealed class FakeWorkerWorkspaceSession(string machine) : IWorkerWorkspaceSession
    {
        public string Machine => machine;
        public string Platform => "linux";
        public TimeSpan CommandTimeout { get; set; } = TimeSpan.FromMinutes(2);
        public bool Answers { get; set; } = true;
        public Exception? SyncFailure { get; set; }
        public int SyncFailuresRemaining { get; set; }
        public int SyncsBeforeFailures { get; set; }
        public int SyncCalls { get; private set; }
        public int ReconnectCalls { get; private set; }
        public Exception? ReconnectFailure { get; set; }
        public int ReconnectFailuresRemaining { get; set; }
        public Func<IReadOnlyList<string>>? RestoreFrozen { get; set; }
        public Task<bool> AnswersAsync(CancellationToken cancellationToken) => Task.FromResult(Answers);
        public string SnapshotId() => "synthetic-snapshot";
        public Dictionary<string, string> BaselineHashes() => new(StringComparer.OrdinalIgnoreCase) { ["a.cs"] = "baseline" };
        public IDisposable Enter() => new NoopScope();
        public Task SyncToHubAsync(CancellationToken cancellationToken)
        {
            SyncCalls++;
            if (SyncCalls <= SyncsBeforeFailures) return Task.CompletedTask;
            if (SyncFailuresRemaining > 0)
            {
                SyncFailuresRemaining--;
                throw SyncFailure ?? new InvalidOperationException("Synthetic sync failure.");
            }

            return Task.CompletedTask;
        }
        public Task RefreshFromHubAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<IReadOnlyList<string>> RestoreFrozenTestsAsync(CancellationToken cancellationToken) =>
            Task.FromResult(RestoreFrozen?.Invoke() ?? (IReadOnlyList<string>)[]);
        public Task ReconnectAsync(CancellationToken cancellationToken)
        {
            ReconnectCalls++;
            if (ReconnectFailuresRemaining > 0)
            {
                ReconnectFailuresRemaining--;
                throw ReconnectFailure ?? new Renci.SshNet.Common.SshConnectionException("Reconnect failed.");
            }

            return Task.CompletedTask;
        }
        public void Dispose() { }

        private sealed class NoopScope : IDisposable
        {
            public void Dispose() { }
        }
    }

    private sealed class CountingSleepGuard : ISleepGuard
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

    [Fact]
    public async Task The_computer_is_kept_awake_while_a_plan_runs_and_released_after()
    {
        PlanRecord plan = ApprovedPlan(Step("one"), Step("two"));
        var guard = new CountingSleepGuard();

        await Runner(Agent(), Pass, sleepGuard: guard).RunPlanAsync(plan.Id, default);

        Assert.Equal(1, guard.Held);
        Assert.Equal(1, guard.Released);
    }
    [Fact]
    public async Task A_step_that_times_out_is_still_checked_because_the_work_may_be_done()
    {
        // The step names no file, so what is under test is only that the check runs after the timeout (a step that names
        // files and changed none is not accepted on a passing check, whatever stopped the model).
        PlanRecord plan = ApprovedPlan(new PlanStepInput("slow", "detail of slow", [], "dotnet build", null));
        var agent = new FakeStepAgent(async (_, _, ct) => { await Task.Delay(Timeout.Infinite, ct); return string.Empty; });

        await Runner(agent, Pass, TimeSpan.FromMilliseconds(150)).RunPlanAsync(plan.Id, default);

        Assert.Single(agent.Calls);
        Assert.Equal(PlanStatus.Done, Store.Get(plan.Id)!.Status);
    }

    [Fact]
    public async Task A_resumed_plan_skips_finished_steps_and_retries_ones_left_running_or_failed()
    {
        PlanRecord plan = ApprovedPlan(Step("one"), Step("two"), Step("three"));
        Store.Update(plan.Id, p => p with
        {
            Status = PlanStatus.Running,
            Steps = p.Steps.Select(s => s.Id switch
            {
                1 => s with { Status = StepStatus.Done, Note = "was done" },
                2 => s with { Status = StepStatus.Running },
                _ => s with { Status = StepStatus.Failed }
            }).ToList()
        });
        FakeStepAgent agent = Agent();

        await Runner(agent, Pass).RunPlanAsync(plan.Id, default);

        Assert.Equal(2, agent.Calls.Count);
        Assert.Contains("(2 of 3): two", agent.Calls[0].Prompt);
        Assert.Contains("was done", agent.Calls[0].Prompt);
        Assert.Equal(PlanStatus.Done, Store.Get(plan.Id)!.Status);
    }

    [Theory]
    [InlineData(PlanStatus.AwaitingApproval)]
    [InlineData(PlanStatus.Rejected)]
    [InlineData(PlanStatus.Done)]
    [InlineData(PlanStatus.Blocked)]
    public async Task A_plan_that_is_not_approved_or_running_is_left_alone(string status)
    {
        PlanRecord plan = NewPlan(Step("x"));
        Store.Update(plan.Id, p => p with { Status = status });
        FakeStepAgent agent = Agent();

        await Runner(agent, Pass).RunPlanAsync(plan.Id, default);

        Assert.Empty(agent.Calls);
        Assert.Equal(status, Store.Get(plan.Id)!.Status);
    }

    [Fact]
    public async Task Stopping_a_running_plan_cancels_the_step_and_blocks_it_with_a_note()
    {
        PlanRecord plan = ApprovedPlan(Step("long running"), Step("later"));
        var started = new TaskCompletionSource();
        var agent = new FakeStepAgent(async (_, _, ct) => { started.TrySetResult(); await Task.Delay(Timeout.Infinite, ct); return string.Empty; });
        PlanRunner runner = Runner(agent, Pass);

        Task run = runner.RunPlanAsync(plan.Id, default);
        await started.Task;
        Assert.True(runner.Stop(plan.Id));
        await run;

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.Equal(StepStatus.Pending, after.Steps[0].Status);
        Assert.Equal("Stopped by the user.", after.Steps[0].Note);
        Assert.Equal(StepStatus.Pending, after.Steps[1].Status);
    }

    [Fact]
    public void Stopping_a_queued_plan_blocks_it_and_stopping_a_plan_that_is_not_running_is_refused()
    {
        PlanRecord queued = ApprovedPlan(Step("x"));
        PlanRecord waiting = NewPlan(Step("y"));
        PlanRunner runner = Runner(Agent(), Pass);

        Assert.True(runner.Stop(queued.Id));
        Assert.Equal(PlanStatus.Blocked, Store.Get(queued.Id)!.Status);
        Assert.False(runner.Stop(waiting.Id));
        Assert.False(runner.Stop(new string('0', 32)));
    }

    [Fact]
    public void The_closing_sentence_becomes_the_note_without_the_via_footer_on_one_line_and_capped()
    {
        Assert.Equal("Made it.", RunText.Summarize("Made it.\n\n_— via hub_"));
        Assert.Equal("a b", RunText.Summarize("a\nb"));
        Assert.Equal(string.Empty, RunText.Summarize(string.Empty));
        string capped = RunText.Summarize(new string('x', 500));
        Assert.True(capped.Length <= 303);
        Assert.EndsWith("...", capped);
    }

    [Fact]
    public async Task Approving_a_plan_raises_the_event_the_runner_listens_for_exactly_once()
    {
        PlanRecord plan = NewPlan(Step("x"));
        var approvals = new List<string>();
        Store.Approved += approvals.Add;

        Store.Approve(plan.Id, autoRetries: 0);
        Store.Approve(plan.Id, autoRetries: 0);

        Assert.Equal([plan.Id], approvals);
        await Task.CompletedTask;
    }
}
