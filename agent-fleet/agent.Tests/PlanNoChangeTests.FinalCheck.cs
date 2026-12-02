using Microsoft.Extensions.Logging.Abstractions;
using static AgentFleet.Tests.TestDoubles;

namespace AgentFleet.Tests;

/// <summary>
/// A step's own check runs the tests of the files it touched, so a step that breaks an older test can pass. When a step's check
/// passes, the plan's whole-project check (the last step's Verify) runs too, before the step's changes are synced back. If it fails,
/// the worker gets one more round in the same conversation, once per attempt. A failure that names a file a later step lists is
/// expected until that step is written, so it gives no round.
/// </summary>
public sealed partial class PlanNoChangeTests
{
    private const string FinalCheckKind = "final-check-round";
    private const string FinalCheckCommand = "final";
    private const string BrokenOldTest = "Exit code: 1\n--- stdout ---\nFAIL test/old.test.ts\nFAILED rejects zero (3 ms)\nTests: 1 failed";

    private int FinalCheckRounds(string planId) => Store.Get(planId)?.Events?.Count(runEvent => runEvent.Kind == FinalCheckKind) ?? 0;

    private static PlanStepInput Listed(string title, string? verify, params string[] files) => new(title, "detail", files, verify, "standard");

    private void SeedFiles(params string[] files)
    {
        foreach (string file in files)
        {
            WriteProjectFile(file, "old");
        }
    }

    // Step 1 edits a.txt; step 2 edits b.txt, which may break the whole project; the last step edits c.txt and b.txt.
    private PlanRecord ThreeStepPlan(string[] lastFiles) => ThreeStepPlan(["b.txt"], lastFiles);

    // The same, with the files the middle step lists named too (to make a file that the middle and the last step both list).
    private PlanRecord ThreeStepPlan(string[] middleFiles, string[] lastFiles) =>
        Store.Approve(Store.Create(new PlanDraft("Three-step plan", "goal", ProjectDirectory, ["a"], ["q?"], ["r"], null, null,
            [
                Listed("setup", "check1", "a.txt"),
                Listed("break", "check2", middleFiles),
                Listed("last", FinalCheckCommand, lastFiles)
            ])).Id)!;

    private FakeStepAgent ThreeStepAgent(string breakText, string repairText, bool lastStepEditsSource = false, params string[] middleStepAlsoWrites) => new((prompt, _, _) =>
    {
        if (prompt.Contains("project's final check", StringComparison.Ordinal))
        {
            WriteProjectFile("b.txt", repairText);
        }
        else if (prompt.Contains("This step (1 of 3)", StringComparison.Ordinal))
        {
            WriteProjectFile("a.txt", "new a");
        }
        else if (prompt.Contains("This step (2 of 3)", StringComparison.Ordinal))
        {
            WriteProjectFile("b.txt", breakText);
            foreach (string file in middleStepAlsoWrites)
            {
                WriteProjectFile(file, "middle step");
            }
        }
        else
        {
            WriteProjectFile("c.txt", "new c");
            WriteProjectFile("b.txt", "fixed");
            if (lastStepEditsSource)
            {
                WriteProjectFile("src/limits.ts", "code");
            }
        }

        return Task.FromResult("Done.");
    });

    // The whole-project command fails while b.txt says "broken"; every other command passes.
    private Func<string, string> ThreeStepVerify(List<string> commands, string failure) => command =>
    {
        commands.Add(command);
        string path = Path.Combine(ProjectDirectory, "b.txt");
        if (command == FinalCheckCommand && File.Exists(path) && File.ReadAllText(path).Contains("broken", StringComparison.Ordinal))
        {
            return failure;
        }

        return Pass(command);
    };

    [Fact]
    public async Task A_passing_step_that_breaks_an_old_test_gets_one_more_round_when_the_whole_project_check_fails()
    {
        SeedFiles("a.txt", "b.txt", "c.txt");
        PlanRecord plan = ThreeStepPlan(["c.txt"]);
        var commands = new List<string>();
        FakeStepAgent agent = ThreeStepAgent(breakText: "broken", repairText: "fixed");

        await RepairRunner(agent, ThreeStepVerify(commands, BrokenOldTest)).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal(4, agent.Calls.Count);
        Assert.Equal(1, FinalCheckRounds(plan.Id));
        string extra = agent.Sessions[1].Messages[1].Text;
        Assert.Contains("the project's final check (`final`) fails now", extra, StringComparison.Ordinal);
        Assert.Contains("FAIL test/old.test.ts", extra, StringComparison.Ordinal);
        // The break may have been made by an earlier step: the note must not tell the worker that only this step is to blame.
        Assert.Contains("this step or in an earlier one", extra, StringComparison.Ordinal);
        Assert.DoesNotContain("Fix what this step broke", extra, StringComparison.Ordinal);
        Assert.Contains(after.Events!, runEvent => runEvent.Kind == FinalCheckKind && runEvent.StepId == 2 &&
            runEvent.Detail.Contains("`final`", StringComparison.Ordinal) && runEvent.Detail.Contains("rejects zero", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_step_the_extra_round_does_not_fix_is_still_done_and_is_given_no_second_round()
    {
        SeedFiles("a.txt", "b.txt", "c.txt");
        PlanRecord plan = ThreeStepPlan(["c.txt"]);
        var commands = new List<string>();
        FakeStepAgent agent = ThreeStepAgent(breakText: "broken", repairText: "still broken");

        await RepairRunner(agent, ThreeStepVerify(commands, BrokenOldTest)).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(StepStatus.Done, after.Steps[1].Status);
        Assert.Equal(1, FinalCheckRounds(plan.Id));
        Assert.Equal(2, agent.Sessions[1].Messages.Count);
        Assert.Equal(PlanStatus.Done, after.Status);
    }

    [Fact]
    public async Task The_runners_failing_tests_header_is_not_named_as_a_failing_test()
    {
        SeedFiles("a.txt", "b.txt", "c.txt");
        PlanRecord plan = ThreeStepPlan(["c.txt"]);
        var commands = new List<string>();
        FakeStepAgent agent = ThreeStepAgent(breakText: "broken", repairText: "fixed");
        const string withHeader = "Exit code: 1\n--- stdout ---\n✖ failing tests:\n✖ rejects zero (3 ms)\nFAIL test/old.test.ts\nTests: 1 failed";

        await RepairRunner(agent, ThreeStepVerify(commands, withHeader)).RunPlanAsync(plan.Id, default);

        PlanRunEvent round = Assert.Single(Store.Get(plan.Id)!.Events!, runEvent => runEvent.Kind == FinalCheckKind);
        Assert.Contains("rejects zero", round.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("failing tests", round.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_extra_round_does_not_use_up_a_round_of_the_rung()
    {
        SeedFiles("a.txt", "b.txt", "c.txt");
        PlanRecord plan = ThreeStepPlan(["c.txt"]);
        var commands = new List<string>();
        FakeStepAgent agent = ThreeStepAgent(breakText: "broken", repairText: "fixed");

        // One round per rung: charged, the extra round would end the rung and the repair would continue in a new conversation.
        await RepairRunner(agent, ThreeStepVerify(commands, BrokenOldTest), roundsPerRung: 1).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal(1, FinalCheckRounds(plan.Id));
        Assert.Equal(2, agent.Sessions[1].Messages.Count);
        Assert.Equal(1, after.Steps[1].Attempts);
    }

    [Fact]
    public async Task A_passing_whole_project_check_gives_no_round_and_the_last_step_runs_its_check_once()
    {
        SeedFiles("a.txt", "b.txt", "c.txt");
        PlanRecord plan = ThreeStepPlan(["c.txt"]);
        var commands = new List<string>();
        FakeStepAgent agent = ThreeStepAgent(breakText: "fine", repairText: "fine");

        await RepairRunner(agent, ThreeStepVerify(commands, BrokenOldTest)).RunPlanAsync(plan.Id, default);

        Assert.Equal(PlanStatus.Done, Store.Get(plan.Id)!.Status);
        Assert.Equal(3, agent.Calls.Count);
        Assert.Equal(0, FinalCheckRounds(plan.Id));
        // Steps 1 and 2 each run the whole-project command once; the last step runs it only as its own check.
        Assert.Equal(3, commands.Count(command => command == FinalCheckCommand));
    }

    [Fact]
    public async Task A_failure_that_names_a_file_a_later_step_lists_gives_no_round()
    {
        SeedFiles("a.txt", "b.txt", "c.txt");
        PlanRecord plan = ThreeStepPlan(["c.txt", "src/limits.ts"]);
        var commands = new List<string>();
        FakeStepAgent agent = ThreeStepAgent(breakText: "broken", repairText: "fixed", lastStepEditsSource: true);
        const string namesLaterFile = "Exit code: 1\n--- stdout ---\nFAIL src/limits.ts\nFAILED rejects zero";

        await RepairRunner(agent, ThreeStepVerify(commands, namesLaterFile)).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal(0, FinalCheckRounds(plan.Id));
        Assert.Single(agent.Sessions[1].Messages);
        Assert.Equal(3, commands.Count(command => command == FinalCheckCommand));
    }

    // Measured: a step's own file failed the project's type check, a later step listed the same file, and the failure was waved
    // through as "expected until that step is written". The step was accepted with the error standing.
    [Fact]
    public async Task A_failure_that_names_a_file_this_step_lists_gives_a_round_even_when_a_later_step_lists_it_too()
    {
        SeedFiles("a.txt", "b.txt", "c.txt");
        PlanRecord plan = ThreeStepPlan(["b.txt", "src/limits.ts"], ["c.txt", "src/limits.ts"]);
        var commands = new List<string>();
        FakeStepAgent agent = ThreeStepAgent(breakText: "broken", repairText: "fixed", lastStepEditsSource: true, "src/limits.ts");
        const string namesSharedFile = "Exit code: 1\n--- stdout ---\nsrc/limits.ts(4,71): error TS2307: Cannot find module './types.js'\nFAILED rejects zero";

        await RepairRunner(agent, ThreeStepVerify(commands, namesSharedFile)).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal(1, FinalCheckRounds(plan.Id));
        string extra = agent.Sessions[1].Messages[1].Text;
        Assert.Contains("the project's final check (`final`) fails now", extra, StringComparison.Ordinal);
        Assert.Contains("`src/limits.ts`", extra, StringComparison.Ordinal);
        Assert.Contains("which this step lists", extra, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failure_that_names_a_later_steps_file_and_one_this_step_lists_gives_a_round()
    {
        SeedFiles("a.txt", "b.txt", "c.txt");
        PlanRecord plan = ThreeStepPlan(["b.txt", "src/own.ts"], ["c.txt", "src/limits.ts"]);
        var commands = new List<string>();
        FakeStepAgent agent = ThreeStepAgent(breakText: "broken", repairText: "fixed", lastStepEditsSource: true, "src/own.ts");
        const string namesBoth = "Exit code: 1\n--- stdout ---\nFAIL src/limits.ts\nFAIL src/own.ts\nFAILED rejects zero";

        await RepairRunner(agent, ThreeStepVerify(commands, namesBoth)).RunPlanAsync(plan.Id, default);

        Assert.Equal(PlanStatus.Done, Store.Get(plan.Id)!.Status);
        Assert.Equal(1, FinalCheckRounds(plan.Id));
        string extra = agent.Sessions[1].Messages[1].Text;
        Assert.Contains("`src/own.ts`", extra, StringComparison.Ordinal);
        Assert.DoesNotContain("`src/limits.ts`", extra, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failure_in_a_file_only_a_later_step_lists_is_still_expected_when_this_step_lists_other_source_files()
    {
        SeedFiles("a.txt", "b.txt", "c.txt");
        PlanRecord plan = ThreeStepPlan(["b.txt", "src/own.ts"], ["c.txt", "src/limits.ts"]);
        var commands = new List<string>();
        FakeStepAgent agent = ThreeStepAgent(breakText: "broken", repairText: "fixed", lastStepEditsSource: true, "src/own.ts");
        const string namesLaterFileOnly = "Exit code: 1\n--- stdout ---\nFAIL src/limits.ts\nFAILED rejects zero";

        await RepairRunner(agent, ThreeStepVerify(commands, namesLaterFileOnly)).RunPlanAsync(plan.Id, default);

        Assert.Equal(PlanStatus.Done, Store.Get(plan.Id)!.Status);
        Assert.Equal(0, FinalCheckRounds(plan.Id));
    }
}
