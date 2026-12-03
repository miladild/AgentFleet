using static AgentFleet.Tests.TestDoubles;

namespace AgentFleet.Tests;

/// <summary>
/// Characterization of one step's loop as it runs today: which check results end a step as done, what a failed check records,
/// what a round that leaves the project worse does, and how a step that runs out of rounds or time is stopped. The project folder
/// is real and git is faked, so "the model changed a file" is something the runner can see.
/// </summary>
public sealed class StepRunnerTests : PlanTestBase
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

    // Git as the runner sees it, over the real project folder: every file in it is "changed or new", and the check is the given function.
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

    private PlanRunner RunnerFor(FakeStepAgent agent, Func<string, string> verify, int roundsPerRung = RepairLadder.DefaultRoundsPerRung,
        Func<DateTimeOffset>? utcNow = null) =>
        new PlanRunnerBuilder(Store).WithAgent(agent).WithTools(RepairTools(verify)).WithRoundsPerRung(roundsPerRung)
            .WithoutDelays().WithUtcNow(utcNow).Build();

    private PlanRecord PlanWith(params PlanStepInput[] steps) =>
        Store.Approve(Store.Create(TestPlans.Draft("Step loop", "goal", ProjectDirectory, steps)).Id)!;

    // A step that names no file, so a passing check is accepted on its own (the no-change rule does not apply to it).
    private static PlanStepInput StepWithNoFiles(string title) => new(title, "detail of " + title, [], "check", "standard");

    // The check reads the project file the fake model writes: "fixed" passes, anything else fails on the named test.
    private static string CheckOfFile(string content) => content == "fixed" ? Pass("check") : FailWith("widget::renders");

    [Fact]
    public async Task Each_step_is_done_on_its_first_passing_check_and_only_the_last_step_records_final_validation()
    {
        PlanRecord plan = PlanWith(StepWithNoFiles("first"), StepWithNoFiles("last"));
        var agent = FakeStepAgent.Replying();

        await RunnerFor(agent, Pass).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal([StepStatus.Done, StepStatus.Done], after.Steps.Select(step => step.Status));
        Assert.Equal(2, agent.Calls.Count);
        Assert.Equal(2, after.Events!.Count(runEvent => runEvent.Kind == RunEventKind.StepDone));
        Assert.Equal(2, after.Events!.Count(runEvent => runEvent.Kind == RunEventKind.CheckPassed));
        PlanRunEvent finalPass = Assert.Single(after.Events!, runEvent => runEvent.Kind == RunEventKind.FinalValidationPassed);
        Assert.Contains("final synced checkout", finalPass.Detail);
    }

    [Fact]
    public async Task A_failing_middle_step_is_recorded_as_a_failed_check_and_a_later_pass_finishes_it()
    {
        // The file exists before the run, so the model's edits are changes to a file, not new files the plan does not name.
        File.WriteAllText(SourceFile, "old");
        PlanRecord plan = PlanWith(StepWithNoFiles("first"), StepWithNoFiles("last"));
        int calls = 0;
        var agent = new FakeStepAgent((_, _, _) =>
        {
            // The first call of the run leaves the check failing; every later call makes it pass.
            File.WriteAllText(SourceFile, ++calls == 1 ? "broken" : "fixed");
            return Task.FromResult("Wrote the file.");
        });

        await RunnerFor(agent, _ => CheckOfFile(File.ReadAllText(SourceFile))).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        PlanRunEvent failed = Assert.Single(after.Events!, runEvent => runEvent.Kind == RunEventKind.CheckFailed);
        Assert.Equal(1, failed.StepId);
        Assert.DoesNotContain(after.Events!, runEvent => runEvent.Kind == RunEventKind.FinalValidationFailed);
        Assert.Equal(3, agent.Calls.Count);
    }

    [Fact]
    public async Task A_failing_last_step_is_recorded_as_failed_final_validation_and_a_later_pass_finishes_the_plan()
    {
        File.WriteAllText(SourceFile, "old");
        PlanRecord plan = PlanWith(StepWithNoFiles("only"));
        int calls = 0;
        var agent = new FakeStepAgent((_, _, _) =>
        {
            File.WriteAllText(SourceFile, ++calls == 1 ? "broken" : "fixed");
            return Task.FromResult("Wrote the file.");
        });

        await RunnerFor(agent, _ => CheckOfFile(File.ReadAllText(SourceFile))).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal(StepStatus.Done, after.Steps[0].Status);
        Assert.Single(after.Events!, runEvent => runEvent.Kind == RunEventKind.FinalValidationFailed);
        Assert.Single(after.Events!, runEvent => runEvent.Kind == RunEventKind.FinalValidationPassed);
        Assert.Equal(2, agent.Calls.Count);
        // The failed check went back into the same conversation rather than starting a new one.
        Assert.Single(agent.Sessions);
    }

    [Fact]
    public async Task A_round_that_leaves_more_failures_than_the_best_round_is_undone_back_to_the_best_round()
    {
        File.WriteAllText(SourceFile, "old");
        PlanRecord plan = PlanWith(new PlanStepInput("fix the widget", "detail", ["a.cs"], "check", "standard"));
        // Round 1 fails on two tests; every later round writes content that fails on four, which is worse than round 1.
        string[] writes = ["one", "broke it"];
        int calls = 0;
        var agent = new FakeStepAgent((_, _, _) =>
        {
            File.WriteAllText(SourceFile, writes[Math.Min(calls++, writes.Length - 1)]);
            return Task.FromResult("Wrote the file.");
        });

        await RunnerFor(agent, _ => File.ReadAllText(SourceFile) switch
        {
            "one" => FailWith("t1", "t2"),
            "broke it" => FailWith("t1", "t2", "t3", "t4"),
            _ => Pass("check")
        }).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        PlanRunEvent undone = after.Events!.First(runEvent => runEvent.Kind == RunEventKind.RoundRolledBack);
        Assert.Equal(2, undone.Round);
        Assert.Contains("left 4 failing where round 1 had 2 failing, so it was undone", undone.Detail);
        Assert.Contains("as they were after round 1", undone.Detail);
        Assert.NotEqual(PlanStatus.Done, after.Status);
    }

    [Fact]
    public async Task A_step_that_never_passes_is_parked_after_its_rounds_and_the_plan_is_blocked()
    {
        PlanRecord plan = PlanWith(new PlanStepInput("fix the widget", "detail", ["a.cs"], "check", "standard"));
        var agent = new FakeStepAgent((_, _, _) =>
        {
            File.WriteAllText(SourceFile, "still broken");
            return Task.FromResult("Tried again.");
        });

        await RunnerFor(agent, _ => FailWith("widget::renders"), roundsPerRung: 2).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.Equal(StepStatus.Parked, after.Steps[0].Status);
        Assert.Contains("every rung of the repair ladder had its rounds", after.Events!
            .Single(runEvent => runEvent.Kind == RunEventKind.StepParked).Detail);
        Assert.DoesNotContain(after.Events!, runEvent => runEvent.Kind == RunEventKind.StepDone);
        Assert.True(agent.Calls.Count > 2, "the ladder gave the step more than one rung of rounds");
    }

    [Fact]
    public async Task A_step_whose_plan_run_deadline_has_passed_is_stopped_before_any_round_starts()
    {
        PlanRecord plan = PlanWith(StepWithNoFiles("late"));
        DateTimeOffset now = DateTimeOffset.UtcNow;
        Store.Update(plan.Id, current => current with { RunDeadlineUtc = now.AddMinutes(-1) });
        var agent = FakeStepAgent.Replying();

        await RunnerFor(agent, Pass, utcNow: () => now).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Empty(agent.Calls);
        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.NotEqual(StepStatus.Done, after.Steps[0].Status);
    }
}
