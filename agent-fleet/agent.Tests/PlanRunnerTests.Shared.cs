using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text;
using Microsoft.Agents.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging;
using static AgentFleet.Tests.TestDoubles;

namespace AgentFleet.Tests;

// Helpers used by more than one test class of this family.
public abstract partial class PlanRunnerTestBase
{
    internal static IReadOnlyList<string> AcceptedOutcomes(PlanRecord plan) =>
        plan.Events!.Where(runEvent => runEvent.Kind == RunEventKind.TestFirst).Select(runEvent => OutcomeOf(runEvent)!).ToArray();

    internal const string BuildOnly = """{"scripts":{"dev":"tsx watch src/index.ts","build":"tsc"}}""";

    internal const string BuildPassOutput = "Exit code: 0\nBuild succeeded.";

    internal static PlanStepInput CodeAndTestsStep(string tier = "standard") =>
        new("Add the rate limit", "Limit requests per client", ["src/limit.cs", "tests/LimitTests.cs"], "dotnet test", tier);

    internal static PlanStepInput CodeOnlyStep() => new("Change the limit", "Change the limit", ["src/limit.cs"], "dotnet test", "standard");

    internal const string EditCheckPassing = "Exit code: 0\n--- stdout ---\nok";

    internal (PlanRecord Plan, FleetOptions Options, FleetHealthMonitor Health, string Project) EditCheckPlan(string? kind = null)
    {
        string project = ScratchPaths.Unique("fleet-edit-check-");
        Directory.CreateDirectory(Path.Combine(project, "src"));
        File.WriteAllText(Path.Combine(project, "src", "shop.ts"), EditCheckStart);
        var worker = new FleetNodeConfig("worker-a", "http://worker.example.test/v1", "m", "worker", "standard",
            Workspace: new FleetWorkerWorkspaceConfig("worker.example.test", "worker", "C:/fleet-test/worker-key.pem",
                "SHA256:synthetic-host-key", "/tmp/fleet-test/workspaces", "linux"));
        FleetOptions options = OptionsWithNodes(worker);
        var health = new FleetHealthMonitor(options, TestHttpClientFactory.Healthy());
        PlanRecord plan = NewPlan(new PlanStepInput("Keep the shop hours right", "Edit the shop hours", ["src/shop.ts"], EditCheckCommand, "standard",
            Kind: kind));
        plan = Store.Update(plan.Id, current => current with { WorkingDirectory = project })!;
        plan = Store.SelectMachine(plan.Id, 1, "worker-a", out string? selectionError)!;
        Assert.Null(selectionError);
        plan = Store.Approve(plan.Id, autoRetries: 0)!;
        return (plan, options, health, project);
    }

    internal PlanRunner EditCheckRunner(IStepAgent agent, Func<string, string> check, IWorkerWorkspaceManager workers, (PlanRecord Plan, FleetOptions Options, FleetHealthMonitor Health, string Project) setup,
        EditCheckSettings? settings = null, TimeSpan? timeout = null, ILogger? logger = null, TestFirstMode testFirst = TestFirstMode.Off) =>
        new PlanRunnerBuilder(Store).WithAgent(agent).WithChecks(check).WithLogger(logger ?? NullLogger.Instance)
            .WithAttemptTimeout(timeout).WithoutDelays().WithFleetOptions(setup.Options).WithHealthMonitor(setup.Health)
            .WithWorkers(workers).WithEditCheck(settings).WithTestFirst(testFirst).Build();

    /// <summary>Answers the step's check in order and repeats the last answer. Other commands are passing and are not counted.</summary>
    internal sealed class EditCheckScript(params string[] answers)
    {
        private int _next;

        public int Calls { get; private set; }

        public string Answer(string command)
        {
            if (command != EditCheckCommand) return EditCheckPassing;
            Calls++;
            return answers[Math.Min(_next++, answers.Length - 1)];
        }
    }

    internal const string EditCheckStart = "const hours = 0;\n";

    internal static readonly TimeSpan EditCheckTimeLimit = TimeSpan.FromSeconds(60);

    internal sealed class EditCheckWorkers(InMemoryWorkerFiles layer, string project, IReadOnlyDictionary<string, string> seed) : IWorkerWorkspaceManager
    {
        public List<EditCheckWorker> Workers { get; } = [];

        public Task<IWorkerWorkspaceSession> StageAsync(WorkerStepScope scope, string machine, CancellationToken cancellationToken)
        {
            var session = new WorkerWorkspaceSession(new WorkerSessionSetup(machine,
                    new FleetWorkerWorkspaceConfig("worker.example.test", "fleet-test", "C:/fleet-test/key", "SHA256:synthetic-host-key",
                        "/tmp/fleet-test/workspaces", "linux"),
                    project, TimeSpan.FromSeconds(1)), NullLogger.Instance, fileAccess: layer);
            foreach ((string relative, string text) in seed)
            {
                layer.Files[session.RemoteRoot + "/" + relative] = text;
            }

            var worker = new EditCheckWorker(session, layer);
            Workers.Add(worker);
            return Task.FromResult<IWorkerWorkspaceSession>(worker);
        }

        public Task<WorkerWorkspaceResume> ResumeInterruptedAsync(WorkerStepScope scope, WorkerWorkspaceBaseline baseline,
            CancellationToken cancellationToken) => Task.FromException<WorkerWorkspaceResume>(new NotSupportedException("No interrupted worker in these tests."));

        public Task<FailFirstCheckResult> RunScratchCheckAsync(ScratchCheckTarget target, IWorkerWorkspaceSession workspace,
            IReadOnlyDictionary<string, byte[]?> overlay, string command, CancellationToken cancellationToken) =>
            Task.FromException<FailFirstCheckResult>(new NotSupportedException("Scratch checks are not supported by this workspace manager."));
    }

    internal static IReadOnlyList<PlanRunEvent> FailFirstEvents(PlanRecord plan) =>
        (plan.Events ?? []).Where(runEvent => runEvent.Kind == RunEventKind.FailFirst).ToArray();

    internal static string FailWith(params string[] failing) => TestDoubles.FailWith(failing);

    internal PlanRunner FrozenRunner(IStepAgent agent, FakeWorkerWorkspaceManager workspaces, FleetOptions options, FleetHealthMonitor health,
        Func<string, string> run, bool enabled = true, HarnessOptions? harness = null) =>
        new PlanRunnerBuilder(Store).WithAgent(agent)
            .WithGitAwareChecks(run)
            .OnWorker(options, health, workspaces).WithoutDelays()
            .WithRoundsPerRung(2).WithFailFirst(FailFirstMode.Off).WithTestFirst(enabled ? TestFirstMode.On : TestFirstMode.Off).WithHarness(harness).Build();

    internal (FleetOptions Options, FleetHealthMonitor Health) HubFleet()
    {
        FleetNodeConfig hub = new("hub", "http://hub.example.test/v1", "m", "hub", "heavy", Fallback: true);
        FleetNodeConfig workerA = new("worker-a", "http://worker-a.example.test/v1", "m", "worker", "standard");
        FleetOptions options = OptionsWithNodes(hub, workerA);
        return (options, new FleetHealthMonitor(options, TestHttpClientFactory.Healthy()));
    }

    internal static PlanStepInput ImplementationStep(string verify = "dotnet build") =>
        new("Implement limits", "Reject zero", ["src/limit.cs"], verify, "standard");

    internal static PlanStepInput LimitTestsStep(string file = "tests/LimitTests.cs") =>
        new("Write limit tests", "Reject zero and negative input", [file], "dotnet test", "standard", Kind: "tests");

    internal FleetModeService ModeService(FleetMode mode)
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["FLEET_CONFIG_PATH"] = Path.Combine(PlansDirectory, "mode-fleet.config.json")
            })
            .Build();
        var service = new FleetModeService(new FleetConfigStore(configuration));
        service.SetMode(mode);
        return service;
    }

    internal static string? OutcomeOf(PlanRunEvent runEvent) =>
        JsonDocument.Parse(runEvent.Detail).RootElement.GetProperty("outcome").GetString();

    internal PlanRunner OwnTestRunner(IStepAgent agent, FakeWorkerWorkspaceManager workspaces, FleetOptions options, FleetHealthMonitor health,
        Func<string, string> run, HarnessOptions? harness = null, int roundsPerRung = 2) =>
        new PlanRunnerBuilder(Store).WithAgent(agent)
            .WithGitAwareChecks(run)
            .OnWorker(options, health, workspaces).WithoutDelays()
            .WithRoundsPerRung(roundsPerRung).WithFailFirst(FailFirstMode.Off).WithTestFirst(TestFirstMode.Off).WithHarness(harness).Build();

    internal const string ParserError =
        "Exit code: 1\n--- stdout ---\n\n--- stderr ---\nAt line:1 char:15\n+ npm run build && npm test\n+               ~~\n" +
        "The token '&&' is not a valid statement separator in this version.\n    + CategoryInfo          : ParserError: (:) [], ParentContainsErrorRecordException";

    internal static List<PlanRequirement> PlanRequirementsOf(params string[] texts) =>
        texts.Select((text, index) => new PlanRequirement("R" + (index + 1), text, [])).ToList();

    internal string ProjectDirectory
    {
        get
        {
            string directory = Path.Combine(PlansDirectory, "project");
            Directory.CreateDirectory(directory);
            return directory;
        }
    }

    internal PlanRecord RepairPlan(string? machine, string scope)
    {
        PlanRecord plan = Store.Create(TestPlans.Draft("Repair", "Fix the widget", ProjectDirectory,
            [Step("fix the widget", "dotnet build", "standard")]));
        if (machine is not null)
        {
            plan = Store.SelectMachine(plan.Id, 1, machine, out string? error)!;
            Assert.Null(error);
        }

        return Store.Approve(plan.Id, recoveryScope: scope, autoRetries: 0, review: PlanSecondOpinion.Off)!;
    }

    internal PlanRunner RepairRunner(FakeStepAgent agent, Func<string, string> verify, FleetOptions? options = null,
        FleetHealthMonitor? health = null, int roundsPerRung = RepairLadder.DefaultRoundsPerRung,
        Func<DateTimeOffset>? utcNow = null, TimeSpan? stepClock = null, TimeSpan? attemptTimeout = null, IPlanNotifier? notifier = null,
        Func<int, TimeSpan>? transientDelay = null, Func<TimeSpan, CancellationToken, Task>? delayAsync = null,
        FleetModeService? modeService = null, HarnessOptions? harness = null) =>
        new PlanRunnerBuilder(Store).WithAgent(agent).WithTools(RepairTools(verify)).WithAttemptTimeout(attemptTimeout)
            .WithFleetOptions(options).WithHealthMonitor(health)
            .WithTransientDelay(transientDelay ?? (_ => TimeSpan.Zero)).WithDelayAsync(delayAsync ?? ((_, _) => Task.CompletedTask))
            .WithUtcNow(utcNow).WithRoundsPerRung(roundsPerRung).WithStepClock(stepClock).WithNotifier(notifier)
            .WithModeService(modeService).WithHarness(harness).Build();

    // Git as the runner sees it, over the real project folder: every file in it is "changed or new", so a file the model
    // writes (or rewrites with other content) shows up in the runner's before and after snapshots.
    internal PlanTools RepairTools(Func<string, string> verify)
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

    internal static readonly TimeSpan ReplayTimeLimit = TimeSpan.FromSeconds(60);

    internal static Task RunThenDeleteTreeAsync(string project, Func<Task> body) => ScratchProject.RunAsync(project, body);

    // Answers each send with what the test scripts; the activity is the one the runner watches for tool calls.
    internal sealed class ScriptedAgent(Func<StepToolActivity, CancellationToken, Task<StepAgentReply>> script) : IStepAgent
    {
        public int Sends;

        public Task<StepAgentReply> RunStepAsync(string prompt, string tier, CancellationToken cancellationToken) =>
            OpenSession().SendAsync(prompt, tier, null, cancellationToken);

        public IStepSession OpenSession() => new ScriptedSession(this);

        internal Task<StepAgentReply> Send(StepToolActivity activity, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Sends);
            return script(activity, cancellationToken);
        }
    }

    internal string SourceFile => Path.Combine(ProjectDirectory, "a.cs");

    internal static PlanStepInput StepWithItsOwnTest() =>
        new("Implement limits", "Reject zero, with a test for it", ["src/limit.cs", LimitTestFile], "dotnet test", "standard");

    internal PlanRunner TestFirstRunner(IStepAgent agent, IWorkerWorkspaceManager workspaces) =>
        new PlanRunnerBuilder(Store).WithAgent(agent).WithChecks(Pass).WithWorkers(workspaces).WithoutDelays()
            .WithTestFirst(TestFirstMode.On).Build();

    internal const string TestsPassOutput = "Exit code: 0\nPassed! - Failed: 0, Passed: 1, Skipped: 0, Total: 1";

    internal static PlanStepInput TestsStep(string? group = null) => new("Write limits tests", "Reject zero and negative input",
        ["tests/LimitTests.cs"], "dotnet test", "standard", ParallelGroup: group, Kind: "tests");

    // The runner reads git's state through the same command runner as the check, so git commands really run in the project
    // folder and the check itself is answered by the fake.
    internal PlanRunner WorkerRunner(FakeStepAgent agent, FakeWorkerWorkspaceManager workspaces, FleetOptions options, FleetHealthMonitor health,
        FailFirstMode mode, Func<string, string>? verify = null) =>
        new PlanRunnerBuilder(Store)
            .WithGitAwareChecks(verify ?? Pass)
            .WithAgent(agent)
            .WithTransientDelay(_ => TimeSpan.Zero)
            .OnWorker(options, health, workspaces)
            .WithDelayAsync((_, _) => Task.CompletedTask)
            .WithFailFirst(mode)
            .Build();

    internal void WriteProject(string packageJson, params string[] otherFiles)
    {
        File.WriteAllText(Path.Combine(ProjectDirectory, "package.json"), packageJson);
        foreach (string file in otherFiles)
        {
            File.WriteAllText(Path.Combine(ProjectDirectory, file), "x");
        }
    }

    internal sealed class WriterAgent(FakeStepAgent inner) : IStepAgent
    {
        public List<string?> Roles { get; } = [];
        public Task<StepAgentReply> RunStepAsync(string prompt, string tier, CancellationToken token) => inner.RunStepAsync(prompt, tier, token);
        public IStepSession OpenSession() => OpenSession(null);
        public IStepSession OpenSession(string? role) { Roles.Add(role); return inner.OpenSession(); }
    }

    // The step's model writes its test in the first message and changes the code in every message after it.
    internal static FakeStepAgent WritesItsOwnTest(string project, RulingBudget budget, string testFile = WrongTest)
    {
        int calls = 0;
        return new FakeStepAgent((_, _, _) =>
        {
            if (calls++ == 0) WriteProjectFile(project, LimitTestFile, testFile);
            WriteProjectFile(project, "src/limit.cs", $"version {calls}\n");
            return Task.FromResult("The code is right; the provider in my test always returns the same price.");
        })
        {
            Auditor = call => call.Role == PlanRunnerToolPolicy.TestRulingRole
                ? budget.Answer(call)
                : new StepAgentReply("The check is sound.", 0, false)
        };
    }

    // The model's rounds in order: round n writes texts[n], and the last text is kept for any later round.
    internal static FakeStepAgent WritesTestRounds(string project, string relative, params string[] texts)
    {
        int round = 0;
        return new FakeStepAgent((_, _, _) =>
        {
            string path = Path.Combine(project, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, texts[Math.Min(round++, texts.Length - 1)]);
            return Task.FromResult("Done.");
        });
    }

    internal static FakeStepAgent WritesTestsOnly(string project) => new((_, _, _) =>
    {
        Directory.CreateDirectory(Path.Combine(project, "tests"));
        File.WriteAllText(Path.Combine(project, "tests", "LimitTests.cs"), "tests\n");
        return Task.FromResult("Done.");
    });

    /// <summary>The real session, with the sync to the hub recorded: each entry is the worker's files at the moment of a sync.</summary>
    internal sealed class EditCheckWorker(WorkerWorkspaceSession session, InMemoryWorkerFiles layer) : IWorkerWorkspaceSession, IEditCheckFiles
    {
        public List<Dictionary<string, string>> Synced { get; } = [];

        public string Machine => session.Machine;
        public string Platform => session.Platform;
        public TimeSpan CommandTimeout => session.CommandTimeout;
        public Task<bool> AnswersAsync(CancellationToken cancellationToken) => Task.FromResult(true);
        public string SnapshotId() => session.SnapshotId();
        public Dictionary<string, string> BaselineHashes() => session.BaselineHashes();
        public IDisposable Enter() => session.Enter();

        public Task SyncToHubAsync(CancellationToken cancellationToken)
        {
            Synced.Add(new Dictionary<string, string>(layer.Files, StringComparer.Ordinal));
            return Task.CompletedTask;
        }

        public Task RefreshFromHubAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task ReconnectAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<IReadOnlyList<string>> RestoreFrozenTestsAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<byte[]?> ReadBytesAsync(string path, CancellationToken cancellationToken) => session.ReadBytesAsync(path, cancellationToken);
        public Task WriteBytesAsync(string path, byte[]? contents, CancellationToken cancellationToken) => session.WriteBytesAsync(path, contents, cancellationToken);
        public string Canonical(string path) => session.Canonical(path);
        public void Dispose() => session.Dispose();
    }

    internal const string BuildFailOutput = "Exit code: 1\nFAILED limits: zero was accepted";

    internal const string EditCheckCommand = "npm test";

    internal sealed class ScriptedSession(ScriptedAgent owner) : IStepSession
    {
        private StepToolActivity? _activity;

        public bool HasHistory { get; private set; }

        public void TrackActivity(StepToolActivity activity) => _activity = activity;

        public async Task<StepAgentReply> SendAsync(string message, string tier, string? machine, CancellationToken cancellationToken)
        {
            StepAgentReply reply = await owner.Send(_activity!, cancellationToken);
            HasHistory = true;
            return reply;
        }
    }

    internal PlanRunner TestFirstRunner(IStepAgent agent, FakeWorkerWorkspaceManager? workspaces, FleetOptions options, FleetHealthMonitor health,
        Func<string> verify, bool enabled = true, string? writer = null, FleetModeService? mode = null) =>
        new PlanRunnerBuilder(Store).WithAgent(agent)
            .WithGitAwareChecks(_ => verify())
            .OnWorker(options, health, workspaces).WithoutDelays()
            .WithRoundsPerRung(2).WithFailFirst(FailFirstMode.Enforce).WithTestFirst(enabled ? TestFirstMode.On : TestFirstMode.Off)
            .WithTestWriterNode(() => writer).WithModeService(mode).Build();
}
