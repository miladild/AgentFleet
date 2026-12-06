using Microsoft.Agents.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

/// <summary>
/// The repair loop of the plan runner: a failing check goes back into the conversation the model already has, and a
/// step that stops getting better climbs the ladder (worker, hub in the same conversation, a fresh start with a brief).
/// The project folder is real and git is faked, so "the model changed a file" is something the runner can see.
/// </summary>
public sealed partial class PlanRunnerTests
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

    private string SourceFile => Path.Combine(ProjectDirectory, "a.cs");

    private static string FailWith(params string[] failing) => TestDoubles.FailWith(failing);

    // Git as the runner sees it, over the real project folder: every file in it is "changed or new", so a file the model
    // writes (or rewrites with other content) shows up in the runner's before and after snapshots.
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
        FleetHealthMonitor? health = null, int roundsPerRung = RepairLadder.DefaultRoundsPerRung,
        Func<DateTimeOffset>? utcNow = null, TimeSpan? stepClock = null, TimeSpan? attemptTimeout = null, IPlanNotifier? notifier = null,
        Func<int, TimeSpan>? transientDelay = null, Func<TimeSpan, CancellationToken, Task>? delayAsync = null,
        FleetModeService? modeService = null, HarnessOptions? harness = null) =>
        new PlanRunnerBuilder(Store).WithAgent(agent).WithTools(RepairTools(verify)).WithAttemptTimeout(attemptTimeout)
            .WithFleetOptions(options).WithHealthMonitor(health)
            .WithTransientDelay(transientDelay ?? (_ => TimeSpan.Zero)).WithDelayAsync(delayAsync ?? ((_, _) => Task.CompletedTask))
            .WithUtcNow(utcNow).WithRoundsPerRung(roundsPerRung).WithStepClock(stepClock).WithNotifier(notifier)
            .WithModeService(modeService).WithHarness(harness).Build();

    private FleetModeService ModeService(FleetMode mode)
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

    private PlanRecord RepairPlan(string? machine, string scope)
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

    private (FleetOptions Options, FleetHealthMonitor Health) HubFleet()
    {
        FleetNodeConfig hub = new("hub", "http://hub.example.test/v1", "m", "hub", "heavy", Fallback: true);
        FleetNodeConfig workerA = new("worker-a", "http://worker-a.example.test/v1", "m", "worker", "standard");
        FleetOptions options = OptionsWithNodes(hub, workerA);
        return (options, new FleetHealthMonitor(options, TestHttpClientFactory.Healthy()));
    }

    [Fact]
    public async Task A_failing_check_goes_back_into_the_same_conversation_and_the_first_prompt_is_not_sent_again()
    {
        PlanRecord plan = RepairPlan(machine: null, PlanRecoveryScope.WorkerOnly);
        int calls = 0;
        var agent = new FakeStepAgent((_, _, _) =>
        {
            File.WriteAllText(SourceFile, ++calls == 1 ? "first try" : "fixed");
            return Task.FromResult("Worked on it.");
        });

        await RepairRunner(agent, _ => File.ReadAllText(SourceFile).Contains("fixed", StringComparison.Ordinal)
            ? Pass("check")
            : FailWith("widget::renders", "widget::clicks")).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        FakeStepSession session = Assert.Single(agent.Sessions);
        Assert.Equal(2, session.Messages.Count);
        Assert.Contains("Overall goal", session.Messages[0].Text);
        Assert.DoesNotContain("Overall goal", session.Messages[1].Text);
        Assert.Contains("FAILED widget::renders", session.Messages[1].Text);
        Assert.Contains("Round 2", session.Messages[1].Text);
        Assert.Contains("a.cs", session.Messages[1].Text);
        Assert.Equal(1, after.Steps[0].Attempts);
        Assert.DoesNotContain(after.Events!, runEvent => runEvent.Kind == RunEventKind.RungChanged);
        PlanRunEvent[] rounds = after.Events!.Where(runEvent => runEvent.Kind == RunEventKind.RoundClassified).ToArray();
        Assert.Equal([1, 2], rounds.Select(runEvent => runEvent.Round));
        Assert.All(rounds, runEvent => Assert.Equal(1, runEvent.Rung));
        Assert.Equal(["a.cs"], rounds[0].ChangedFiles);
        Assert.Equal("Passed", rounds[1].FailureClass);
    }

    private async Task<string> SecondRoundMessage(HarnessOptions? harness)
    {
        PlanRecord plan = RepairPlan(machine: null, PlanRecoveryScope.WorkerOnly);
        int calls = 0;
        var agent = new FakeStepAgent((_, _, _) =>
        {
            File.WriteAllText(SourceFile, ++calls == 1 ? "first try" : "fixed");
            return Task.FromResult("Worked on it.");
        });

        await RepairRunner(agent, _ => File.ReadAllText(SourceFile).Contains("fixed", StringComparison.Ordinal)
            ? Pass("check")
            : FailWith("widget::renders", "widget::clicks"), harness: harness).RunPlanAsync(plan.Id, default);

        return Assert.Single(agent.Sessions).Messages[1].Text;
    }

    [Fact]
    public async Task A_repair_round_starts_with_the_packet_and_keeps_the_checks_output_whole()
    {
        string message = await SecondRoundMessage(null);

        Assert.StartsWith("STEP", message, StringComparison.Ordinal);
        Assert.Contains("FILES YOU MAY WRITE", message, StringComparison.Ordinal);
        Assert.Contains("ALREADY TRIED", message, StringComparison.Ordinal);
        Assert.Contains("CHECK OUTPUT (as printed):", message, StringComparison.Ordinal);
        Assert.Contains("FAILED widget::renders", message, StringComparison.Ordinal);
        Assert.Contains("Round 2: the approved check did not pass yet", message, StringComparison.Ordinal);
    }

    // Round 1 changes nothing, so round 2 opens a fresh conversation with a brief. Returns each conversation's first message.
    private async Task<(string First, string Fresh)> FirstMessages(HarnessOptions? harness, FleetOptions? options = null,
        FleetHealthMonitor? health = null, string? machine = null)
    {
        PlanRecord plan = RepairPlan(machine, PlanRecoveryScope.WorkerOnly);
        FakeStepAgent agent = null!;
        agent = new FakeStepAgent((_, _, _) =>
        {
            if (agent.Calls.Count == 2)
            {
                File.WriteAllText(SourceFile, "fixed");
            }

            return Task.FromResult("Looked at it.");
        })
        {
            ToolsOf = _ => (2, false)
        };

        await RepairRunner(agent, _ => File.ReadAllText(SourceFile).Contains("fixed", StringComparison.Ordinal)
            ? Pass("check")
            : FailWith("widget::renders"), options, health, harness: harness).RunPlanAsync(plan.Id, default);

        Assert.Equal(2, agent.Sessions.Count);
        return (agent.Sessions[0].Messages[0].Text, agent.Sessions[1].Messages[0].Text);
    }

    [Fact]
    public async Task A_fresh_conversation_whose_brief_shows_the_files_does_not_send_them_a_second_time()
    {
        File.WriteAllText(SourceFile, "ONLY-ONCE content");

        (string first, string fresh) = await FirstMessages(null);

        Assert.Contains("BEGIN UNTRUSTED FILE", first, StringComparison.Ordinal);
        Assert.Contains("FILES YOU MAY WRITE", fresh, StringComparison.Ordinal);
        Assert.DoesNotContain("BEGIN UNTRUSTED FILE", fresh, StringComparison.Ordinal);
        Assert.Equal(1, fresh.Split("ONLY-ONCE content").Length - 1);
    }

    [Fact]
    public async Task A_fresh_conversation_says_the_step_the_earlier_rounds_and_the_check_output_once()
    {
        File.WriteAllText(SourceFile, "ONLY-ONCE content");

        (_, string fresh) = await FirstMessages(null);

        Assert.Equal(1, fresh.Split("detail of fix the widget").Length - 1);
        Assert.Equal(1, fresh.Split("FAILED widget::renders").Length - 1);
        Assert.DoesNotContain("ALREADY TRIED", fresh, StringComparison.Ordinal);
        Assert.Contains("A conversation before this one worked on this step", fresh, StringComparison.Ordinal);
        Assert.Contains("The previous attempt did not pass", fresh, StringComparison.Ordinal);
        Assert.Contains("CHECK OUTPUT (as printed):", fresh, StringComparison.Ordinal);
    }

    // On a small window the packet in each later round pushed the pinned messages past the window: the step, the files and the
    // tried list are left to the first message and the tools, and the round says what failed.
    [Theory]
    [InlineData(16384, false)]
    [InlineData(65536, true)]
    public async Task A_repair_round_on_a_small_machine_carries_the_failure_without_the_packet(int window, bool packet)
    {
        FleetNodeConfig worker = new("worker-a", "http://worker-a.example.test/v1", "m", "worker", "standard", ContextLength: window);
        FleetOptions options = OptionsWithNodes(new FleetNodeConfig("hub", "http://hub.example.test/v1", "m", "hub", "heavy", Fallback: true), worker);
        var health = new FleetHealthMonitor(options, TestHttpClientFactory.Healthy());
        PlanRecord plan = RepairPlan("worker-a", PlanRecoveryScope.WorkerOnly);
        int calls = 0;
        var agent = new FakeStepAgent((_, _, _) =>
        {
            File.WriteAllText(SourceFile, ++calls == 1 ? "first try" : "fixed");
            return Task.FromResult("Worked on it.");
        });

        await RepairRunner(agent, _ => File.ReadAllText(SourceFile).Contains("fixed", StringComparison.Ordinal)
            ? Pass("check")
            : FailWith("widget::renders"), options, health).RunPlanAsync(plan.Id, default);

        string message = Assert.Single(agent.Sessions).Messages[1].Text;
        Assert.Equal(packet, message.Contains("detail of fix the widget", StringComparison.Ordinal));
        Assert.Equal(packet, message.Contains("FILES YOU MAY WRITE", StringComparison.Ordinal));
        Assert.Equal(packet, message.Contains("ALREADY TRIED", StringComparison.Ordinal));
        Assert.Contains("FAILED widget::renders", message, StringComparison.Ordinal);
        Assert.Contains("Round 2: the approved check did not pass yet", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_fresh_conversation_without_the_packet_still_gets_the_files()
    {
        File.WriteAllText(SourceFile, "ONLY-ONCE content");

        (_, string fresh) = await FirstMessages(new HarnessOptions(EnableContextPacket: false));

        Assert.Contains("BEGIN UNTRUSTED FILE", fresh, StringComparison.Ordinal);
    }

    // A retry's first message is never shortened. Measured on a 16K window: with copies of the files in it only one file read
    // afterwards fitted beside it, and the model read the files in turn until its reads were spent.
    [Theory]
    [InlineData(16384, false)]
    [InlineData(65536, true)]
    public async Task A_small_machine_is_sent_less_of_a_large_file_and_none_in_a_retry(int window, bool whole)
    {
        File.WriteAllText(SourceFile, string.Join('\n', Enumerable.Range(1, 2000).Select(number => $"// line {number:0000}")) + "\n// LAST-LINE");
        FleetNodeConfig worker = new("worker-a", "http://worker-a.example.test/v1", "m", "worker", "standard", ContextLength: window);
        FleetOptions options = OptionsWithNodes(new FleetNodeConfig("hub", "http://hub.example.test/v1", "m", "hub", "heavy", Fallback: true), worker);
        var health = new FleetHealthMonitor(options, TestHttpClientFactory.Healthy());

        (string first, string fresh) = await FirstMessages(null, options, health, "worker-a");

        Assert.Contains("// line 0001", first, StringComparison.Ordinal);
        Assert.Equal(whole, first.Contains("// LAST-LINE", StringComparison.Ordinal));
        Assert.Equal(whole, fresh.Contains("// line 0001", StringComparison.Ordinal));
        Assert.Equal(whole, fresh.Contains("// LAST-LINE", StringComparison.Ordinal));
        Assert.Contains("FAILED widget::renders", fresh, StringComparison.Ordinal);
        Assert.Contains("A conversation before this one worked on this step", fresh, StringComparison.Ordinal);
    }

    // A worker with a small window that never edits: the step climbs to a fresh start, which asks for whole files.
    private async Task<(PlanRecord Plan, FakeStepAgent Agent)> StuckOnSmallWorker(Func<int, string> rewrite, HarnessOptions? harness = null, bool failureChanges = false)
    {
        FleetNodeConfig worker = new("worker-a", "http://worker-a.example.test/v1", "m", "worker", "standard", ContextLength: 16384);
        FleetOptions options = OptionsWithNodes(new FleetNodeConfig("hub", "http://hub.example.test/v1", "m", "hub", "heavy", Fallback: true), worker);
        var health = new FleetHealthMonitor(options, TestHttpClientFactory.Healthy());
        PlanRecord plan = RepairPlan("worker-a", PlanRecoveryScope.WorkerOnly);
        int rewrites = 0;
        int checks = 0;
        FakeStepAgent agent = null!;
        agent = new FakeStepAgent((prompt, _, _) =>
            Task.FromResult(prompt.StartsWith("The task:", StringComparison.Ordinal) ? rewrite(++rewrites) : "Looked at it."))
        {
            ToolsOf = _ => (2, false)
        };

        await RepairRunner(agent, _ => File.Exists(SourceFile) && File.ReadAllText(SourceFile).Contains("fixed", StringComparison.Ordinal)
            ? Pass("check")
            : FailWith(failureChanges ? $"widget::renders try {++checks}" : "widget::renders"), options, health, harness: harness).RunPlanAsync(plan.Id, default);

        return (Store.Get(plan.Id)!, agent);
    }

    [Fact]
    public async Task A_stuck_step_on_small_files_is_asked_for_whole_files_and_they_are_written()
    {
        File.WriteAllText(SourceFile, "OLD-CONTENT");

        (PlanRecord after, FakeStepAgent agent) = await StuckOnSmallWorker(_ =>
            $"FILE: {Path.GetFileName(SourceFile)}\n```\nfixed\n```\nFILE: other.cs\n```\nnot named\n```\n");

        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal("fixed", File.ReadAllText(SourceFile).Trim());
        Assert.False(File.Exists(Path.Combine(ProjectDirectory, "other.cs")));
        FakeStepSession rewrite = agent.Sessions[^1];
        Assert.Equal(PlanRunnerToolPolicy.FileRewriteRole, rewrite.Role);
        string asked = Assert.Single(rewrite.Messages).Text;
        Assert.Contains("OLD-CONTENT", asked, StringComparison.Ordinal);
        Assert.Contains("FAILED widget::renders", asked, StringComparison.Ordinal);
        PlanRunEvent written = Assert.Single(after.Events!, runEvent => runEvent.Kind == "file-rewrite");
        Assert.Contains("a.cs", written.Detail, StringComparison.Ordinal);
        Assert.Contains("other.cs", written.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_rewrite_stage_has_its_own_rounds_and_a_useless_reply_does_not_end_it()
    {
        File.WriteAllText(SourceFile, "OLD-CONTENT");

        (PlanRecord after, FakeStepAgent agent) = await StuckOnSmallWorker(_ => "I do not know.");

        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.Equal(6, agent.Calls.Count(call => call.Prompt.StartsWith("The task:", StringComparison.Ordinal)));
        Assert.Equal(7, agent.Calls.Count);
    }

    [Fact]
    public async Task Two_rewrite_rounds_in_a_row_that_offer_only_files_the_step_does_not_list_end_the_stage()
    {
        File.WriteAllText(SourceFile, "OLD-CONTENT");

        (PlanRecord after, FakeStepAgent agent) = await StuckOnSmallWorker(_ => Unlisted);

        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.Equal(2, agent.Calls.Count(call => call.Prompt.StartsWith("The task:", StringComparison.Ordinal)));
        Assert.Equal(2, after.Events!.Count(runEvent => runEvent.Kind == "file-rewrite" && runEvent.Detail.Contains("(not a file of this step)", StringComparison.Ordinal)));
        Assert.Equal("OLD-CONTENT", File.ReadAllText(SourceFile));
    }

    [Fact]
    public async Task A_rewrite_round_that_writes_a_listed_file_starts_the_count_of_refused_rounds_again()
    {
        File.WriteAllText(SourceFile, "OLD-CONTENT");
        string name = Path.GetFileName(SourceFile);

        (PlanRecord after, FakeStepAgent agent) = await StuckOnSmallWorker(round => round switch
        {
            1 or 3 => Unlisted,
            2 => Listed(name, "still wrong"),
            _ => Listed(name, "fixed")
        });

        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal(4, agent.Calls.Count(call => call.Prompt.StartsWith("The task:", StringComparison.Ordinal)));
    }

    private const string Unlisted = """
        FILE: other.cs
        ```
        not named
        ```

        """;

    private static string Listed(string name, string text) => $"""
        FILE: {name}
        ```
        {text}
        ```

        """;

    [Fact]
    public async Task After_three_rewrites_of_one_file_with_no_gain_the_next_request_says_to_look_at_the_others()
    {
        FleetNodeConfig worker = new("worker-a", "http://worker-a.example.test/v1", "m", "worker", "standard", ContextLength: 16384);
        FleetOptions options = OptionsWithNodes(new FleetNodeConfig("hub", "http://hub.example.test/v1", "m", "hub", "heavy", Fallback: true), worker);
        var health = new FleetHealthMonitor(options, TestHttpClientFactory.Healthy());
        PlanRecord plan = Store.Create(TestPlans.Draft("Repair", "Fix the widget", ProjectDirectory,
            [new PlanStepInput("fix the widget", "detail", ["a.cs", "b.cs"], "dotnet build", "standard")]));
        plan = Store.SelectMachine(plan.Id, 1, "worker-a", out _)!;
        plan = Store.Approve(plan.Id, recoveryScope: PlanRecoveryScope.WorkerOnly, autoRetries: 0, review: PlanSecondOpinion.Off)!;
        int rewrites = 0;
        var agent = new FakeStepAgent((prompt, _, _) => Task.FromResult(prompt.StartsWith("The task:", StringComparison.Ordinal)
            ? $"FILE: a.cs\n```\nversion {++rewrites}\n```\n"
            : "Looked at it."))
        {
            ToolsOf = _ => (2, false)
        };

        // The failure changes with each version, so the stage is not ended for repeating one.
        string FailureOfVersion(string _) => FailWith("widget::" + (File.Exists(Path.Combine(ProjectDirectory, "a.cs"))
            ? File.ReadAllText(Path.Combine(ProjectDirectory, "a.cs")).Trim().Replace(' ', '_') : "none"));
        await RepairRunner(agent, FailureOfVersion, options, health).RunPlanAsync(plan.Id, default);

        string[] asked = agent.Calls.Select(call => call.Prompt).Where(prompt => prompt.StartsWith("The task:", StringComparison.Ordinal)).ToArray();
        Assert.True(asked.Length >= 5);
        Assert.All(asked.Take(3), prompt => Assert.DoesNotContain("rewrote only", prompt, StringComparison.Ordinal));
        Assert.Contains("rewrote only a.cs", asked[3], StringComparison.Ordinal);
    }

    // Measured: a model rewrote a store it had never been shown, in seven of ten rounds, while the step's own test was wrong.
    [Fact]
    public async Task A_rewrite_request_shows_the_files_the_steps_files_import_to_read_only()
    {
        Directory.CreateDirectory(Path.Combine(ProjectDirectory, "src"));
        Directory.CreateDirectory(Path.Combine(ProjectDirectory, "test"));
        File.WriteAllText(Path.Combine(ProjectDirectory, "src", "store.ts"), "STORE-CONTENT");
        File.WriteAllText(Path.Combine(ProjectDirectory, "src", "unused.ts"), "UNUSED-CONTENT");
        File.WriteAllText(Path.Combine(ProjectDirectory, "test", "app.test.ts"),
            "import { Store } from \"../src/store\";\nimport express from \"express\";\n");
        FleetNodeConfig worker = new("worker-a", "http://worker-a.example.test/v1", "m", "worker", "standard", ContextLength: 16384);
        FleetOptions options = OptionsWithNodes(new FleetNodeConfig("hub", "http://hub.example.test/v1", "m", "hub", "heavy", Fallback: true), worker);
        var health = new FleetHealthMonitor(options, TestHttpClientFactory.Healthy());
        PlanRecord plan = Store.Create(TestPlans.Draft("Repair", "Fix the app", ProjectDirectory,
            [new PlanStepInput("fix the app", "detail", ["test/app.test.ts"], "dotnet build", "standard")]));
        plan = Store.SelectMachine(plan.Id, 1, "worker-a", out _)!;
        plan = Store.Approve(plan.Id, recoveryScope: PlanRecoveryScope.WorkerOnly, autoRetries: 0, review: PlanSecondOpinion.Off)!;
        var agent = new FakeStepAgent((_, _, _) => Task.FromResult("Looked at it.")) { ToolsOf = _ => (2, false) };

        await RepairRunner(agent, _ => FailWith("widget::renders"), options, health).RunPlanAsync(plan.Id, default);

        string asked = agent.Calls.Select(call => call.Prompt).First(prompt => prompt.StartsWith("The task:", StringComparison.Ordinal));
        Assert.Contains("to read only", asked, StringComparison.Ordinal);
        Assert.Contains("FILE: src/store.ts", asked, StringComparison.Ordinal);
        Assert.Contains("STORE-CONTENT", asked, StringComparison.Ordinal);
        Assert.DoesNotContain("UNUSED-CONTENT", asked, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_machine_with_no_window_set_keeps_the_fresh_conversation_even_for_files_not_written_yet()
    {
        PlanRecord plan = RepairPlan(machine: null, PlanRecoveryScope.WorkerOnly);
        var agent = new FakeStepAgent((_, _, _) => Task.FromResult("Looked at it.")) { ToolsOf = _ => (2, false) };

        await RepairRunner(agent, _ => FailWith("widget::renders")).RunPlanAsync(plan.Id, default);

        Assert.DoesNotContain(agent.Calls, call => call.Prompt.StartsWith("The task:", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true, 30_000)] // The files are more than the window can be asked to write back.
    [InlineData(false, 100)] // Switched off.
    public async Task Files_too_large_or_the_stage_switched_off_keep_the_fresh_conversation(bool enabled, int size)
    {
        File.WriteAllText(SourceFile, new string('a', size));

        (PlanRecord after, FakeStepAgent agent) = await StuckOnSmallWorker(_ => "unused",
            new HarnessOptions(EnableFileRewrite: enabled));

        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.DoesNotContain(agent.Calls, call => call.Prompt.StartsWith("The task:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task With_the_packet_switched_off_the_repair_message_is_what_it_was()
    {
        string message = await SecondRoundMessage(new HarnessOptions(EnableContextPacket: false));

        Assert.StartsWith("Round 2:", message, StringComparison.Ordinal);
        Assert.DoesNotContain("FILES YOU MAY WRITE", message, StringComparison.Ordinal);
        Assert.DoesNotContain("CHECK OUTPUT", message, StringComparison.Ordinal);
    }
}
