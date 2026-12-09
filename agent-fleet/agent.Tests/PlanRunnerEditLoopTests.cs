using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

/// <summary>
/// A round that the edit-loop watch ended (the same tests kept failing after edits) is followed by a round in a new conversation
/// within the same attempt: the old conversation is going round in circles, and no attempt is spent on leaving it. A climb of the
/// ladder decides first. A parallel group's first attempt that looped is retried in a new conversation too. The project folder is
/// real and git is faked, as in the other repair tests.
/// </summary>
public sealed class PlanRunnerEditLoopTests : PlanRunnerTestBase
{
    private const string EditLoopKind = "edit-loop-ended";

    /// <summary>One message to a conversation of <see cref="LoopAgent"/>: which conversation, which message of it, and its text.</summary>
    private sealed record LoopCall(int Session, int Message, string Text, StepToolActivity? Activity);

    /// <summary>
    /// A model whose conversations are all kept, with the activity the runner gave each message, so a test can end a round as the
    /// edit-loop watch would and see which conversation the next round went to.
    /// </summary>
    private sealed class LoopAgent(Func<LoopCall, string> script) : IStepAgent
    {
        private readonly object _gate = new();

        public List<List<LoopCall>> Sessions { get; } = [];

        public Task<StepAgentReply> RunStepAsync(string prompt, string tier, CancellationToken cancellationToken) =>
            OpenSession().SendAsync(prompt, tier, null, cancellationToken);

        public IStepSession OpenSession()
        {
            lock (_gate)
            {
                var messages = new List<LoopCall>();
                Sessions.Add(messages);
                return new LoopSession(this, Sessions.Count - 1, messages);
            }
        }

        // An auditor of a check finds it sound.
        public IStepSession OpenSession(string? role) => role is null ? OpenSession() : new SoundCheckSession();

        internal string Send(LoopCall call, List<LoopCall> messages)
        {
            lock (_gate)
            {
                messages.Add(call);
            }

            return script(call);
        }
    }

    private sealed class LoopSession(LoopAgent owner, int index, List<LoopCall> messages) : IStepSession
    {
        private PlanStepPromptData? _promptData;
        private StepToolActivity? _activity;

        public bool HasHistory { get; private set; }

        public void ConfigurePrompt(PlanStepPromptData? data) => _promptData = data;

        public void TrackActivity(StepToolActivity activity) => _activity = activity;

        public async Task<StepAgentReply> SendAsync(string message, string tier, string? machine, CancellationToken cancellationToken)
        {
            PlanStepPromptData? data = _promptData;
            _promptData = null;
            if (data is not null)
            {
                message = await PlanPromptComposition.ComposeAsync(message, data);
            }

            string text = owner.Send(new LoopCall(index, messages.Count, message, _activity), messages);
            HasHistory = true;
            return new StepAgentReply(text, 1, true);
        }
    }

    private sealed class SoundCheckSession : IStepSession
    {
        public bool HasHistory { get; private set; }

        public Task<StepAgentReply> SendAsync(string message, string tier, string? machine, CancellationToken cancellationToken)
        {
            HasHistory = true;
            return Task.FromResult(new StepAgentReply("The check is sound.", 0, false));
        }
    }

    // What the invoker does when the watch stops a round: the round is marked, with the names that kept failing.
    private static void EndForEditLoop(StepToolActivity? activity)
    {
        Assert.NotNull(activity);
        Assert.NotNull(activity.EditLoop);
        activity.EditLoopNames = ["t1"];
        activity.EndedForEditLoop = true;
    }

    private static string ReadSource(string path) => File.Exists(path) ? File.ReadAllText(path) : string.Empty;

    private PlanRunner Runner(LoopAgent agent, Func<string, string> verify, int roundsPerRung, FleetOptions? options = null, FleetHealthMonitor? health = null) =>
        new PlanRunnerBuilder(Store).WithAgent(agent).WithTools(RepairTools(verify)).WithFleetOptions(options).WithHealthMonitor(health)
            .WithRoundsPerRung(roundsPerRung).WithoutDelays().Build();

    private PlanRecord TwoStepPlan() =>
        Store.Approve(Store.Create(TestPlans.Draft("Plan", "goal", ProjectDirectory,
        [
            new PlanStepInput("edit a", "detail", ["a.cs"], "check1", "standard"),
            new PlanStepInput("last", "detail", ["b.cs"], "final", "standard")
        ])).Id, autoRetries: 0)!;

    // Step 1 writes a different a.cs each round, so no round changes nothing; its first round is ended for an edit loop.
    private LoopAgent EditLoopOnFirstRound()
    {
        int rounds = 0;
        return new LoopAgent(call =>
        {
            if (call.Text.Contains("This step (2 of 2)", StringComparison.Ordinal))
            {
                File.WriteAllText(Path.Combine(ProjectDirectory, "b.cs"), "new b");
                return "Done.";
            }

            if (++rounds == 1)
            {
                EndForEditLoop(call.Activity);
            }

            File.WriteAllText(SourceFile, "round " + rounds);
            return "Done.";
        });
    }

    private Func<string, string> FirstRoundFails() =>
        command => command == "check1" && ReadSource(SourceFile) == "round 1" ? FailWith("t1") : Pass(command);

    private static List<PlanRunEvent> StepEvents(PlanRecord plan, int stepId, string kind) =>
        [.. plan.Events!.Where(runEvent => runEvent.StepId == stepId && runEvent.Kind == kind)];

    [Fact]
    public async Task After_a_round_ended_for_an_edit_loop_the_next_round_runs_in_a_new_conversation_in_the_same_attempt()
    {
        PlanRecord plan = TwoStepPlan();
        LoopAgent agent = EditLoopOnFirstRound();

        await Runner(agent, FirstRoundFails(), roundsPerRung: 3).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        // Step 1: two conversations of one message each; the second starts with the whole task, not a follow-up.
        List<List<LoopCall>> stepOne = [.. agent.Sessions.Where(session => session.Count > 0 && session[0].Text.Contains("This step (1 of 2)", StringComparison.Ordinal))];
        Assert.Equal(2, stepOne.Count);
        Assert.All(stepOne, session => Assert.Single(session));
        Assert.Contains("FAILED t1", stepOne[1][0].Text, StringComparison.Ordinal);

        List<PlanRunEvent> started = StepEvents(after, 1, RunEventKind.AttemptStarted);
        Assert.Equal([(1, 1), (1, 2)], started.Select(runEvent => (runEvent.Attempt ?? 0, runEvent.Round ?? 0)));
        PlanRunEvent ended = Assert.Single(StepEvents(after, 1, EditLoopKind));
        Assert.Equal(1, ended.Attempt);
        Assert.Contains("t1", ended.Detail, StringComparison.Ordinal);
        Assert.Contains("3 test runs", ended.Detail, StringComparison.Ordinal);
        Assert.Equal(1, after.Steps[0].Attempts);
    }

    [Fact]
    public async Task A_round_that_also_climbs_the_ladder_is_decided_by_the_climb()
    {
        PlanRecord plan = TwoStepPlan();
        LoopAgent agent = EditLoopOnFirstRound();

        await Runner(agent, FirstRoundFails(), roundsPerRung: 1).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        PlanRunEvent climb = Assert.Single(StepEvents(after, 1, RunEventKind.RungChanged));
        Assert.Equal(RepairLadder.FreshRung, climb.Rung);
        List<PlanRunEvent> started = StepEvents(after, 1, RunEventKind.AttemptStarted);
        Assert.Equal(2, started.Count);
        Assert.Equal(RepairLadder.FreshRung, started[1].Rung);
        Assert.Single(StepEvents(after, 1, EditLoopKind));
    }

    [Fact]
    public async Task Without_an_edit_loop_the_next_round_goes_on_in_the_same_conversation()
    {
        PlanRecord plan = TwoStepPlan();
        int rounds = 0;
        var agent = new LoopAgent(call =>
        {
            if (call.Text.Contains("This step (2 of 2)", StringComparison.Ordinal))
            {
                File.WriteAllText(Path.Combine(ProjectDirectory, "b.cs"), "new b");
                return "Done.";
            }

            File.WriteAllText(SourceFile, "round " + ++rounds);
            return "Done.";
        });

        await Runner(agent, FirstRoundFails(), roundsPerRung: 3).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal(2, agent.Sessions[0].Count);
        Assert.Empty(StepEvents(after, 1, EditLoopKind));
    }

    [Fact]
    public async Task A_parallel_first_attempt_that_looped_is_retried_in_a_new_conversation_in_the_same_attempt()
    {
        FleetNodeConfig hub = new("hub", "http://hub.example.test/v1", "m", "hub", "heavy", Fallback: true);
        FleetOptions options = OptionsWithNodes(hub,
            WorkerNodes.Worker(),
            new FleetNodeConfig("worker-b", "http://worker-b.example.test/v1", "m", "worker", "light"));
        var health = new FleetHealthMonitor(options, TestHttpClientFactory.Healthy());
        PlanRecord plan = Store.Approve(Store.Create(TestPlans.Draft("Group", "Two at once", ProjectDirectory,
        [
            new PlanStepInput("write the first file", "detail", ["one.txt"], "check one", "standard", ParallelGroup: "pair"),
            new PlanStepInput("write the second file", "detail", ["two.txt"], "check two", "light", ParallelGroup: "pair"),
            new PlanStepInput("validate everything", "detail", ["a.cs"], "check all", "standard")
        ])).Id, recoveryScope: PlanRecoveryScope.WorkerOnly, autoRetries: 0)!;
        int firstChecks = 0;
        int firstRounds = 0;
        var agent = new LoopAgent(call =>
        {
            bool first = call.Text.Contains("write the first file", StringComparison.Ordinal) && call.Message == 0;
            string name = first ? "one.txt"
                : call.Text.Contains("write the second file", StringComparison.Ordinal) ? "two.txt" : "a.cs";
            if (first && Interlocked.Increment(ref firstRounds) == 1)
            {
                EndForEditLoop(call.Activity);
            }

            File.WriteAllText(Path.Combine(ProjectDirectory, name), "content " + Guid.NewGuid());
            return "Wrote " + name;
        });

        await Runner(agent, command => command switch
        {
            "check one" when ++firstChecks == 1 => FailWith("one::exists"),
            _ => Pass(command)
        }, RepairLadder.DefaultRoundsPerRung, options, health).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        List<List<LoopCall>> firstStep = [.. agent.Sessions.Where(session =>
            session.Count > 0 && session[0].Text.Contains("(1 of 3): write the first file", StringComparison.Ordinal))];
        // The looped conversation got no second message; the retry opened its own and started from the whole task.
        Assert.Equal(2, firstStep.Count);
        Assert.All(firstStep, session => Assert.Single(session));
        Assert.Contains("FAILED one::exists", firstStep[1][0].Text, StringComparison.Ordinal);
        Assert.Single(StepEvents(after, 1, EditLoopKind));
        Assert.Equal(1, after.Steps[0].Attempts);
    }

    [Fact]
    public void An_ordinary_step_gets_the_watch_and_a_test_first_tests_step_does_not()
    {
        PlanRecord plan = NewPlan(Step("one"));
        StepEventScope at = StepEventScope.For(new StepAttempt(plan, plan.Steps[0], 1, "standard"), null, null, 1, 1);
        var conversation = new RoundContext(new SoundCheckSession(), 1, 1);
        var stuckLog = new StuckStepLog(Store, NullLogger.Instance, new StuckStepGuard(new HarnessOptions()));

        var watch = new ToolWatch(Store, new PlanRunnerOptions(), stuckLog);
        Assert.NotNull(watch.Start(conversation, at, null, () => false).Activity.EditLoop);
        Assert.Null(watch.Start(conversation, at, null, () => false, testsStep: true).Activity.EditLoop);

        var off = new ToolWatch(Store, new PlanRunnerOptions { Harness = new HarnessOptions(EditLoopAfterRuns: 0) }, stuckLog);
        Assert.Null(off.Start(conversation, at, null, () => false).Activity.EditLoop);
    }
}
