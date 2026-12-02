using static AgentFleet.Tests.TestDoubles;

namespace AgentFleet.Tests;

public sealed partial class PlanContextTests : ContextTestBase
{
    [Fact]
    public async Task A_failing_step_is_told_about_scratch_files_it_left_behind_that_the_plan_does_not_name()
    {
        PlanRecord plan = Approved(Plans, Step("Write the tests", "a.txt"));
        int checks = 0;
        var tools = new PlanTools(Plans, Valid, (command, _, _) =>
            Task.FromResult(command.StartsWith("git ", StringComparison.Ordinal) || ++checks > 1 ? "Exit code: 0\n--- stdout ---\nok" : "Exit code: 1\n--- stdout ---\nunexpected file found"), Journal);
        var agent = new FakeStepAgent((_, _, _) =>
        {
            File.WriteAllText(File1, "the real file");
            File.WriteAllText(Path.Combine(_project, "scratch-experiment.txt"), "left over");
            return Task.FromResult("Done.");
        });
        var runner = RecordingRunner(agent, tools);

        await runner.RunPlanAsync(plan.Id, default);

        // The failing check named the file, and the passing check after it still asks about it: the extra round is the third call.
        Assert.Equal(3, agent.Calls.Count);
        Assert.Contains("scratch-experiment.txt", agent.Calls[1].Prompt);
        Assert.Contains("does not name", agent.Calls[1].Prompt);
        Assert.Contains("were created and are not part of this step: scratch-experiment.txt", agent.Calls[2].Prompt);
        PlanRecord after = Plans.Get(plan.Id)!;
        // The only step is the last one, so its check is the runner's final validation.
        Assert.Contains(after.Events!, e => e.Kind == RunEventKind.FinalValidationFailed && e.Detail.Contains("scratch-experiment.txt"));
        Assert.Contains(after.Events!, e => e.Kind == RunEventKind.StepDone && e.Detail.Contains("scratch-experiment.txt"));
        Assert.True(File.Exists(Path.Combine(_project, "scratch-experiment.txt")), "the fleet reports leftovers, it never deletes them");
    }

    [Fact]
    public async Task A_file_named_by_any_step_of_the_plan_is_not_a_scratch_file()
    {
        PlanRecord plan = Approved(Plans, Step("Write a", "a.txt"), Step("Write b", "b.txt"));
        var agent = new FakeStepAgent((prompt, _, _) =>
        {
            // Step one also writes step two's file early: named by the plan, so not a stray.
            File.WriteAllText(File1, "a");
            File.WriteAllText(Path.Combine(_project, "b.txt"), "b");
            return Task.FromResult("ok");
        });

        await Runner(agent).RunPlanAsync(plan.Id, default);

        Assert.DoesNotContain(Plans.Get(plan.Id)!.Events!, e => e.Kind == RunEventKind.StepDone && e.Detail.Contains("does not name"));
    }

    [Fact]
    public async Task A_step_that_names_a_folder_passes_once_the_folder_exists_and_its_files_are_not_scratch_files()
    {
        // Measured on a real fleet: a step naming "test/" was failed three times after its check passed, because the
        // folder was looked for as a file, and the plan blocked overnight.
        PlanRecord plan = Approved(Plans, Step("Write the tests", "test/"));
        var agent = new FakeStepAgent((_, _, _) =>
        {
            Directory.CreateDirectory(Path.Combine(_project, "test"));
            File.WriteAllText(Path.Combine(_project, "test", "slug.test.js"), "test");
            return Task.FromResult("Done.");
        });

        // Git sees the test the model wrote: a step that names test files is only done when one of them changed.
        await Runner(agent, gitSeesFiles: true).RunPlanAsync(plan.Id, default);

        PlanRecord after = Plans.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Single(agent.Calls);
        Assert.DoesNotContain(after.Events!, e => e.Kind == RunEventKind.StepDone && e.Detail.Contains("does not name"));
    }

    [Fact]
    public async Task A_step_that_names_a_pattern_its_files_already_match_passes_on_its_check()
    {
        // Measured: "Run all tests" named test/*.test.ts, the fleet looked for a file called "*.test.ts", and a check that
        // passed all 22 tests failed three times and blocked the plan.
        Directory.CreateDirectory(Path.Combine(_project, "test"));
        File.WriteAllText(Path.Combine(_project, "test", "app.test.ts"), "test");
        // The step that runs the suite is the last step of a plan with another before it: a step that only runs the tests is
        // not asked to change them.
        PlanRecord plan = Approved(Plans, Step("Prepare", "a.txt"), Step("Run all tests", "test/*.test.ts"));
        var agent = new FakeStepAgent((prompt, _, _) =>
        {
            if (prompt.Contains("(1 of 2)"))
            {
                File.WriteAllText(File1, "prepared");
            }

            return Task.FromResult("All 22 tests passed.");
        });

        await Runner(agent).RunPlanAsync(plan.Id, default);

        Assert.Equal(PlanStatus.Done, Plans.Get(plan.Id)!.Status);
        Assert.Equal(2, agent.Calls.Count);
    }

    [Fact]
    public async Task A_pattern_nothing_matches_yet_needs_a_matching_file_and_names_the_files_it_matches()
    {
        PlanRecord plan = Approved(Plans, Step("Write the tests", "test/**/*.test.ts"));
        int calls = 0;
        var agent = new FakeStepAgent((_, _, _) =>
        {
            // The first attempt writes nothing; the second writes a test in a sub-folder.
            if (++calls == 2)
            {
                Directory.CreateDirectory(Path.Combine(_project, "test", "server"));
                File.WriteAllText(Path.Combine(_project, "test", "server", "slug.test.ts"), "test");
            }

            return Task.FromResult("Done.");
        });

        await Runner(agent, gitSeesFiles: true).RunPlanAsync(plan.Id, default);

        PlanRecord after = Plans.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal(2, agent.Calls.Count);
        Assert.Contains(after.Events!, e => e.Kind == RunEventKind.FinalValidationFailed && e.Detail.Contains("*.test.ts"));
        Assert.DoesNotContain(after.Events!, e => e.Kind == RunEventKind.StepDone && e.Detail.Contains("does not name"));
    }

    [Fact]
    public void A_pattern_names_the_files_it_matches_and_a_single_star_stays_in_its_folder()
    {
        string tests = Path.Combine(_project, "test");
        Assert.True(FleetPlanContext.Names(Path.Combine(tests, "*.test.ts"), Path.Combine(tests, "app.test.ts")));
        Assert.False(FleetPlanContext.Names(Path.Combine(tests, "*.test.ts"), Path.Combine(tests, "server", "app.test.ts")));
        Assert.True(FleetPlanContext.Names(Path.Combine(tests, "**", "*.test.ts"), Path.Combine(tests, "app.test.ts")));
        Assert.True(FleetPlanContext.Names(Path.Combine(tests, "**", "*.test.ts"), Path.Combine(tests, "server", "app.test.ts")));
        Assert.False(FleetPlanContext.Names(Path.Combine(tests, "*.test.ts"), Path.Combine(tests, "app.ts")));
        Assert.True(FleetPlanContext.Names(tests, Path.Combine(tests, "app.test.ts")));
        Assert.False(FleetPlanContext.Names(Path.Combine(_project, "a.txt"), Path.Combine(_project, "a.txt.bak")));
    }
}
