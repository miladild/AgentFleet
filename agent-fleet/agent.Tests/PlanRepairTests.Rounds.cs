using Microsoft.Extensions.AI;
using Microsoft.Agents.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

public sealed partial class PlanRunnerTests
{
    // What the fake model writes in each round and what the check then says about those files.
    private static string ChecksOf(string content) => content switch
    {
        "fixed" => Pass("check"),
        "one" => FailWith("t1", "t2"),
        "broke it" => FailWith("t1", "t2", "t3", "t4"),
        "broke the build" => "Exit code: 1\n--- stdout ---\nsrc/a.ts(3,5): error TS2322: Type 'string' is not assignable to type 'number'.",
        "two" => FailWith("t1", "t3"),
        "two again" => FailWith("t2", "t4"),
        "broke the suite" => PlanCheckOutputFixtures.SuiteThatDidNotLoad,
        _ => FailWith("t1", "t2", "t3")
    };

    // Measured: a test file that called a hook it had not imported ran no test, was counted as one failing name, and every
    // later round that ran the tests was undone as worse than it.
    [Fact]
    public async Task A_round_that_ran_the_tests_is_kept_after_a_round_in_which_no_test_ran()
    {
        (PlanRecord after, _) = await RunWritingAsync(["broke the suite", "one", "fixed"]);

        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.DoesNotContain(after.Events!, runEvent => runEvent.Kind == RunEventKind.RoundRolledBack);
    }

    [Fact]
    public async Task A_round_in_which_no_test_ran_is_undone_after_a_round_that_ran_them()
    {
        (PlanRecord after, _) = await RunWritingAsync(["one", "broke the suite", "fixed"]);

        Assert.Equal(PlanStatus.Done, after.Status);
        PlanRunEvent undone = Assert.Single(after.Events!, runEvent => runEvent.Kind == RunEventKind.RoundRolledBack);
        Assert.Equal(2, undone.Round);
        Assert.Contains("code that does not build", undone.Detail);
    }

    private async Task<(PlanRecord Plan, FakeStepAgent Agent)> RunWritingAsync(string[] writes, int roundsPerRung = 3, bool allowHub = false)
    {
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();
        PlanRecord plan = RepairPlan("worker-a", allowHub ? PlanRecoveryScope.AllowHubRescue : PlanRecoveryScope.WorkerOnly);
        int calls = 0;
        var agent = new FakeStepAgent((_, _, _) =>
        {
            File.WriteAllText(SourceFile, writes[Math.Min(calls++, writes.Length - 1)]);
            return Task.FromResult($"Wrote {writes[Math.Min(calls - 1, writes.Length - 1)]}.");
        });
        await RepairRunner(agent, _ => ChecksOf(File.ReadAllText(SourceFile)), options, health, roundsPerRung).RunPlanAsync(plan.Id, default);
        return (Store.Get(plan.Id)!, agent);
    }

    [Fact]
    public async Task A_step_that_is_getting_closer_is_not_moved_up_a_rung_for_having_used_its_rounds()
    {
        // Four failing, then three, then two, then done, with two rounds allowed on a rung. Rounds that improve are free, so the
        // worker keeps its conversation and its machine all the way; charged, the second round would have ended the rung.
        (PlanRecord after, FakeStepAgent agent) = await RunWritingAsync(["broke it", "three", "one", "fixed"], roundsPerRung: 2, allowHub: true);

        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.DoesNotContain(after.Events!, runEvent => runEvent.Kind == RunEventKind.RungChanged);
        Assert.Equal(4, agent.Calls.Count);
        Assert.All(agent.Calls, call => Assert.Equal("worker-a", call.Machine));
    }

    [Fact]
    public async Task A_step_that_stands_still_is_still_moved_up_after_its_rounds()
    {
        // The same number failing round after round is not progress: two rounds, then the climb.
        (PlanRecord after, _) = await RunWritingAsync(["two", "two again", "fixed"], roundsPerRung: 2, allowHub: true);

        Assert.Equal(PlanStatus.Done, after.Status);
        PlanRunEvent climb = Assert.Single(after.Events!, runEvent => runEvent.Kind == RunEventKind.RungChanged);
        Assert.Equal(RepairLadder.HubRung, climb.Rung);
    }

    [Fact]
    public async Task A_round_that_breaks_more_tests_is_undone_and_the_next_message_says_so()
    {
        File.WriteAllText(Path.Combine(ProjectDirectory, "earlier.cs"), "an earlier step's work");

        (PlanRecord after, FakeStepAgent agent) = await RunWritingAsync(["one", "broke it", "fixed"]);

        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal("fixed", File.ReadAllText(SourceFile));
        Assert.Equal("an earlier step's work", File.ReadAllText(Path.Combine(ProjectDirectory, "earlier.cs")));
        PlanRunEvent undone = Assert.Single(after.Events!, runEvent => runEvent.Kind == RunEventKind.RoundRolledBack);
        Assert.Equal("RolledBack", undone.FailureClass);
        Assert.Equal(2, undone.Round);
        Assert.Equal(["a.cs"], undone.ChangedFiles);
        Assert.Contains("4 failing where round 1 had 2 failing, so it was undone", undone.Detail);
        // What the model is told: what happened, what it broke, and the check output of the state it is in now.
        string message = Assert.Single(agent.Sessions).Messages[2].Text;
        Assert.Contains("Round 2 made the check worse, so the fleet undid it", message);
        Assert.Contains("It broke: t3, t4.", message);
        Assert.Contains("NOTE: your edits to a.cs were reverted because failures increased from 2 failing to 4 failing. The files are back to the content shown above.", message);
        Assert.Contains("read them again before you edit", message);
        Assert.Contains("FAILED t1", message);
        Assert.DoesNotContain("FAILED t4", message);
        Assert.DoesNotContain("Since your last round", message);
    }

    [Fact]
    public async Task The_files_really_are_the_best_rounds_when_the_round_after_a_bad_one_is_checked()
    {
        string seenAtRoundThree = string.Empty;
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();
        PlanRecord plan = RepairPlan("worker-a", PlanRecoveryScope.WorkerOnly);
        string[] writes = ["one", "broke it", "one"];
        int calls = 0;
        var agent = new FakeStepAgent((_, _, _) =>
        {
            // The model's file tools run before the check: what it finds on disk at the start of round 3 is round 1's file.
            if (calls == 2)
            {
                seenAtRoundThree = File.ReadAllText(SourceFile);
            }

            File.WriteAllText(SourceFile, writes[Math.Min(calls++, writes.Length - 1)]);
            return Task.FromResult("Done.");
        });

        await RepairRunner(agent, _ => ChecksOf(File.ReadAllText(SourceFile)), options, health).RunPlanAsync(plan.Id, default);

        Assert.Equal("one", seenAtRoundThree);
    }

    [Fact]
    public async Task A_round_whose_code_no_longer_builds_is_undone_even_when_it_names_fewer_failures()
    {
        (PlanRecord after, FakeStepAgent agent) = await RunWritingAsync(["one", "broke the build", "fixed"]);

        Assert.Equal(PlanStatus.Done, after.Status);
        PlanRunEvent undone = Assert.Single(after.Events!, runEvent => runEvent.Kind == RunEventKind.RoundRolledBack);
        Assert.Contains("code that does not build (1 error code) where round 1 had 2 failing", undone.Detail);
        string message = Assert.Single(agent.Sessions).Messages[2].Text;
        Assert.Contains("Round 2 made the check worse", message);
        Assert.Contains("code that does not build (1 error code) where round 1 had 2 failing. It broke: TS2322.", message);
        Assert.Contains("Repair ladder: 2 failed rounds, reached rung 1 (the requested tier); 1 round was undone because the check got worse",
            FleetPlanStore.ToReportMarkdown(after));
    }

    [Fact]
    public async Task A_round_that_ties_the_best_is_kept_and_becomes_the_state_to_go_back_to()
    {
        // 2 failing, 2 failing (other names: kept, and now the best), then 3 failing: back to the second round's file.
        (PlanRecord after, _) = await RunWritingAsync(["one", "two again", "three", "three"], roundsPerRung: 5);

        PlanRunEvent[] undone = after.Events!.Where(runEvent => runEvent.Kind == RunEventKind.RoundRolledBack).ToArray();
        Assert.NotEmpty(undone);
        Assert.All(undone, runEvent => Assert.Contains("had 2 failing", runEvent.Detail));
        Assert.Equal("two again", File.ReadAllText(SourceFile));
        Assert.DoesNotContain(after.Events!, runEvent => runEvent.Kind == RunEventKind.RoundRolledBack && runEvent.Rung == 1 && runEvent.Round == 2);
    }

    [Fact]
    public async Task After_an_undone_round_the_next_one_is_compared_with_the_state_the_project_is_in()
    {
        // Round 3 changes nothing and the project is back at round 1's state: the same failures, no change: a stall.
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();
        PlanRecord plan = RepairPlan("worker-a", PlanRecoveryScope.WorkerOnly);
        int calls = 0;
        var agent = new FakeStepAgent((_, _, _) =>
        {
            if (++calls <= 2)
            {
                File.WriteAllText(SourceFile, calls == 1 ? "one" : "broke it");
            }

            return Task.FromResult("Done.");
        });

        await RepairRunner(agent, _ => ChecksOf(File.ReadAllText(SourceFile)), options, health).RunPlanAsync(plan.Id, default);

        PlanRunEvent[] rounds = Store.Get(plan.Id)!.Events!.Where(runEvent => runEvent.Kind == RunEventKind.RoundClassified).ToArray();
        Assert.Equal(nameof(FailureClass.CodeProgress), rounds[0].FailureClass);
        Assert.Equal(nameof(FailureClass.CodeProgress), rounds[1].FailureClass);
        Assert.Equal(nameof(FailureClass.Stall), rounds[2].FailureClass);
        // It was the best round's state that the third check ran on, not the undone round's.
        Assert.Equal(rounds[0].FailureSignature, rounds[2].FailureSignature);
        Assert.NotEqual(rounds[1].FailureSignature, rounds[2].FailureSignature);
        Assert.Equal("one", File.ReadAllText(SourceFile));
    }

    [Fact]
    public async Task A_step_that_ends_without_passing_leaves_the_project_at_its_best_state_and_says_so()
    {
        (PlanRecord after, _) = await RunWritingAsync(["three", "one", "broke it", "broke it", "broke it", "broke it", "broke it"]);

        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.Equal("one", File.ReadAllText(SourceFile));
        Assert.Contains("left as it was after its best round (round 2, 2 failing)", after.Steps[0].Note);
        Assert.Contains(after.Events!, runEvent => runEvent.Kind == RunEventKind.PlanBlocked && runEvent.Detail.Contains("best round (round 2"));
    }

    [Fact]
    public async Task A_conversation_that_starts_after_an_undone_round_is_told_about_it_in_its_brief()
    {
        (PlanRecord after, FakeStepAgent agent) = await RunWritingAsync(["one", "broke it", "broke it", "broke it", "fixed"]);

        Assert.Equal(PlanStatus.Done, after.Status);
        string brief = agent.Sessions[1].Messages[0].Text;
        Assert.Contains("Round 2 on worker-a: changed a.cs; the check then failed on t1, t2, t3, t4.", brief);
        Assert.Contains("It left the step worse than the best round before it, so it was undone.", brief);
        // The fresh conversation is told the check's output for the state the project is in (the best round's), not the worst round's.
        string wrong = brief[brief.IndexOf("CHECK OUTPUT (as printed):", StringComparison.Ordinal)..
            brief.IndexOf("A conversation before this one worked", StringComparison.Ordinal)];
        Assert.Contains("FAILED t1", wrong);
        Assert.DoesNotContain("FAILED t3", wrong);
    }

    [Fact]
    public async Task A_round_that_changed_only_a_lock_file_made_no_progress_and_climbs_at_once()
    {
        PlanRecord plan = RepairPlan("worker-a", PlanRecoveryScope.WorkerOnly);
        int calls = 0;
        var agent = new FakeStepAgent((_, _, _) =>
        {
            // The model ran an install: the lock file changed, no source file did, and it called no edit tool.
            File.WriteAllText(Path.Combine(ProjectDirectory, "package-lock.json"), $"{{ \"run\": {++calls} }}");
            if (calls == 2)
            {
                File.WriteAllText(SourceFile, "fixed");
            }

            return Task.FromResult("Installed things.");
        })
        {
            ToolsOf = _ => (3, false)
        };

        await RepairRunner(agent, _ => ChecksOf(File.Exists(SourceFile) ? File.ReadAllText(SourceFile) : "none")).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        PlanRunEvent first = after.Events!.First(runEvent => runEvent.Kind == RunEventKind.RoundClassified);
        Assert.Equal(nameof(FailureClass.NoOp), first.FailureClass);
        Assert.Equal(["package-lock.json"], first.ChangedFiles);
        Assert.Contains("only lock or generated files, so not counted as progress", first.Detail);
        PlanRunEvent climb = Assert.Single(after.Events!, runEvent => runEvent.Kind == RunEventKind.RungChanged);
        Assert.Contains("the last round made no edit and changed no file apart from lock or generated files", climb.Detail);
        Assert.Equal(PlanStatus.Done, after.Status);
    }
}
