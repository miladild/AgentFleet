using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

// Runner-level tests of the edit check on a worker: a real worker session over an in-memory file layer, a scripted model that
// edits the file through the file tools, and a check whose answers are scripted in order (the last one repeats). The worker
// records what it would send to the hub at each sync, so a test can see the files the hub would receive.
public sealed partial class PlanRunnerTestsEditCheck : PlanRunnerTestBase
{
    private static string EditCheckFailing(int count) =>
        "Exit code: 1\n--- stdout ---\n" + string.Join('\n', Enumerable.Range(1, count).Select(index => $"✖ shop hours case {index} (1ms)"));

    private static string EditCheckNotLoading => PlanCheckOutputFixtures.Round01;

    /// <summary>A model that makes the given edits to the step's file in its first round, through the file tools, then answers.</summary>
    private static FakeStepAgent EditingAgent(List<string> replies, params (string Old, string New)[] edits)
    {
        int round = 0;
        return new FakeStepAgent(async (_, _, cancellationToken) =>
        {
            if (round++ > 0) return "Done.";
            foreach ((string oldText, string newText) in edits)
            {
                replies.Add(await WorkspaceTools.EditFileAsync("src/shop.ts", oldText, newText, null, cancellationToken));
            }

            return "Done.";
        });
    }

    private static (string Old, string New) HoursEdit(int from) => ($"hours = {from};", $"hours = {from + 1};");

    private static string SyncedShop(Dictionary<string, string> files) =>
        Assert.Single(files, file => file.Key.EndsWith("/src/shop.ts", StringComparison.Ordinal)).Value;

    [Fact]
    public async Task A_run_that_stops_improving_ends_at_its_best_state_in_the_worker_before_the_sync()
    {
        var setup = EditCheckPlan();
        var layer = new InMemoryWorkerFiles { Remote = _ => string.Empty };
        var workers = new EditCheckWorkers(layer, setup.Project, new Dictionary<string, string> { ["src/shop.ts"] = EditCheckStart });
        var script = new EditCheckScript(EditCheckFailing(3), EditCheckFailing(2), EditCheckFailing(5), EditCheckFailing(5), EditCheckFailing(5),
            EditCheckFailing(5), EditCheckPassing);
        var replies = new List<string>();
        FakeStepAgent agent = EditingAgent(replies, Enumerable.Range(0, 5).Select(index => HoursEdit(index)).ToArray());

        await EditCheckRunner(agent, script.Answer, workers, setup).RunPlanAsync(setup.Plan.Id, default).WaitAsync(EditCheckTimeLimit);

        // The fifth edit is the one that makes the run stop improving for the fourth time in a row: the files go back to the best state.
        Assert.Contains("Restored: the last 4 edits did not help. The files are back at the best state so far (2 failing)", replies[4]);
        Assert.Equal("const hours = 1;\n", SyncedShop(Assert.Single(workers.Workers).Synced[0]));
        PlanRecord after = Store.Get(setup.Plan.Id)!;
        Assert.EndsWith("Edit check: 6 checks, 0 refused, 1 restored, best 2 failing, not switched off.",
            Assert.Single(after.Events!, e => e.Kind == RunEventKind.AttemptEnded && e.Detail.Contains("Edit check:", StringComparison.Ordinal)).Detail);
    }

    [Fact]
    public async Task A_passing_edit_in_the_worker_waits_for_the_listed_files_that_are_left_but_not_for_a_frozen_test()
    {
        var setup = EditCheckPlan();
        const string cart = "src/cart.ts";
        const string frozen = "src/shop.test.ts";
        File.WriteAllText(Path.Combine(setup.Project, cart), EditCheckStart);
        File.WriteAllText(Path.Combine(setup.Project, frozen), "accepted");
        Store.Update(setup.Plan.Id, plan => plan with { Steps = [plan.Steps[0] with { Files = ["src/shop.ts", cart, frozen] }] });
        Store.AddFrozenTests(setup.Plan.Id, new PlanFrozenTestSet(1, EditCheckCommand, [new PlanFrozenTestFile(frozen, "0")]));
        var layer = new InMemoryWorkerFiles { Remote = _ => string.Empty };
        var workers = new EditCheckWorkers(layer, setup.Project,
            new Dictionary<string, string> { ["src/shop.ts"] = EditCheckStart, [cart] = EditCheckStart });
        var replies = new List<string>();
        var stops = new List<bool>();
        int round = 0;
        var agent = new FakeStepAgent(async (_, _, cancellationToken) =>
        {
            if (round++ > 0) return "Done.";
            foreach (string file in new[] { "src/shop.ts", cart })
            {
                replies.Add(await WorkspaceTools.EditFileAsync(file, "hours = 0;", "hours = 1;", null, cancellationToken));
                stops.Add(EditCheckContext.Current!.StopRequested);
            }

            return "Done.";
        });

        await new PlanRunnerBuilder(Store).WithAgent(agent).WithTools(RepairTools(new EditCheckScript(EditCheckFailing(3), EditCheckPassing).Answer))
            .WithoutDelays().WithFleetOptions(setup.Options).WithHealthMonitor(setup.Health).WithWorkers(workers).WithEditCheck(null).Build()
            .RunPlanAsync(setup.Plan.Id, default).WaitAsync(EditCheckTimeLimit);

        Assert.Equal([false, false], stops);
        Assert.Contains($"were not changed: {cart}. ", replies[0], StringComparison.Ordinal);
        Assert.Contains("All checks pass.", replies[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_breaking_edit_in_the_worker_is_refused_and_the_file_is_unchanged_before_the_sync()
    {
        var setup = EditCheckPlan();
        var layer = new InMemoryWorkerFiles { Remote = _ => string.Empty };
        var workers = new EditCheckWorkers(layer, setup.Project, new Dictionary<string, string> { ["src/shop.ts"] = EditCheckStart });
        var script = new EditCheckScript(EditCheckFailing(3), EditCheckNotLoading, EditCheckPassing);
        var replies = new List<string>();
        FakeStepAgent agent = EditingAgent(replies, ("hours = 0;", "hours (= 0;"));

        await EditCheckRunner(agent, script.Answer, workers, setup).RunPlanAsync(setup.Plan.Id, default).WaitAsync(EditCheckTimeLimit);

        Assert.StartsWith("Error: nothing was changed in src/shop.ts. After this edit the project no longer loads:", replies[0]);
        Assert.Equal(EditCheckStart, SyncedShop(Assert.Single(workers.Workers).Synced[0]));
        Assert.Equal(PlanStatus.Done, Store.Get(setup.Plan.Id)!.Status);
    }

    [Fact]
    public async Task With_the_switch_off_no_check_runs_after_an_edit_and_the_edits_stand()
    {
        var setup = EditCheckPlan();
        var layer = new InMemoryWorkerFiles { Remote = _ => string.Empty };
        var workers = new EditCheckWorkers(layer, setup.Project, new Dictionary<string, string> { ["src/shop.ts"] = EditCheckStart });
        var script = new EditCheckScript(EditCheckPassing);
        var replies = new List<string>();
        FakeStepAgent agent = EditingAgent(replies, HoursEdit(0), HoursEdit(1));

        await EditCheckRunner(agent, script.Answer, workers, setup, settings: new EditCheckSettings { Enabled = false })
            .RunPlanAsync(setup.Plan.Id, default).WaitAsync(EditCheckTimeLimit);

        Assert.All(replies, reply => Assert.DoesNotContain("[Check after this edit", reply));
        Assert.Equal(1, script.Calls);
        Assert.Equal("const hours = 2;\n", SyncedShop(Assert.Single(workers.Workers).Synced[0]));
        Assert.DoesNotContain(Store.Get(setup.Plan.Id)!.Events!, e => e.Detail.Contains("Edit check:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_tests_step_is_never_checked_after_its_edits_when_test_first_is_on()
    {
        var setup = EditCheckPlan(kind: "tests");
        var layer = new InMemoryWorkerFiles { Remote = _ => string.Empty };
        var workers = new EditCheckWorkers(layer, setup.Project, new Dictionary<string, string> { ["src/shop.ts"] = EditCheckStart });
        var script = new EditCheckScript(TestsFailOutput);
        var replies = new List<string>();
        FakeStepAgent agent = EditingAgent(replies, HoursEdit(0));

        await EditCheckRunner(agent, script.Answer, workers, setup, testFirst: TestFirstMode.On).RunPlanAsync(setup.Plan.Id, default)
            .WaitAsync(EditCheckTimeLimit);

        Assert.DoesNotContain(replies, reply => reply.Contains("[Check after this edit", StringComparison.Ordinal));
        Assert.DoesNotContain(Store.Get(setup.Plan.Id)!.Events!, e => e.Detail.Contains("Edit check:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_tests_kind_step_with_test_first_off_is_checked_after_its_edits_like_any_other_step()
    {
        var setup = EditCheckPlan(kind: "tests");
        var layer = new InMemoryWorkerFiles { Remote = _ => string.Empty };
        var workers = new EditCheckWorkers(layer, setup.Project, new Dictionary<string, string> { ["src/shop.ts"] = EditCheckStart });
        var script = new EditCheckScript(EditCheckFailing(3), EditCheckPassing);
        var replies = new List<string>();
        FakeStepAgent agent = EditingAgent(replies, HoursEdit(0));

        await EditCheckRunner(agent, script.Answer, workers, setup).RunPlanAsync(setup.Plan.Id, default).WaitAsync(EditCheckTimeLimit);

        Assert.Contains(replies, reply => reply.Contains("[Check after this edit", StringComparison.Ordinal));
        Assert.Contains(Store.Get(setup.Plan.Id)!.Events!, e => e.Detail.Contains("Edit check:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_worker_without_byte_access_gets_no_edit_check()
    {
        var setup = EditCheckPlan();
        var workspaces = new FakeWorkerWorkspaceManager(NothingToRecover);
        var script = new EditCheckScript(EditCheckPassing);

        await EditCheckRunner(FakeStepAgent.Replying(), script.Answer, workspaces, setup).RunPlanAsync(setup.Plan.Id, default).WaitAsync(EditCheckTimeLimit);

        Assert.Equal(1, script.Calls);
        Assert.DoesNotContain(Store.Get(setup.Plan.Id)!.Events!, e => e.Detail.Contains("Edit check:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_timed_out_attempt_puts_the_best_state_back_once_before_the_sync()
    {
        var setup = EditCheckPlan();
        var layer = new InMemoryWorkerFiles { Remote = _ => string.Empty };
        var workers = new EditCheckWorkers(layer, setup.Project, new Dictionary<string, string> { ["src/shop.ts"] = EditCheckStart });
        var script = new EditCheckScript(EditCheckFailing(3), EditCheckFailing(2), EditCheckFailing(5), EditCheckPassing);
        var log = new RecordingLogger();
        int round = 0;
        var agent = new FakeStepAgent(async (_, _, cancellationToken) =>
        {
            if (round++ > 0) return "Done.";
            await WorkspaceTools.EditFileAsync("src/shop.ts", "hours = 0;", "hours = 1;", null, cancellationToken);
            await WorkspaceTools.EditFileAsync("src/shop.ts", "hours = 1;", "hours = 2;", null, cancellationToken);
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return "Done.";
        });

        await EditCheckRunner(agent, script.Answer, workers, setup, timeout: TimeSpan.FromSeconds(3), logger: log)
            .RunPlanAsync(setup.Plan.Id, default).WaitAsync(EditCheckTimeLimit);

        // The timed-out round is the first attempt; its worker is the first one staged, and it is synced before anything else.
        Assert.Equal("const hours = 1;\n", SyncedShop(workers.Workers[0].Synced[0]));
        Assert.Equal(1, log.Messages.Count(line => line.Contains("attempt 1: edit check finished", StringComparison.Ordinal)));
    }

    // Runner-level: a passing step that left scratch files has them removed in the worker's copy too, in one remote command, as well as
    // on the hub, so they cannot come back with the next sync.
    [Fact]
    public async Task A_passing_worker_step_has_its_scratch_files_removed_on_the_worker_as_well_as_on_the_hub()
    {
        var setup = EditCheckPlan();
        var layer = new InMemoryWorkerFiles { Remote = _ => string.Empty };
        var workers = new EditCheckWorkers(layer, setup.Project, new Dictionary<string, string> { ["src/shop.ts"] = EditCheckStart });
        // The worker prints back the files it removed, NUL separated; a folder removal prints nothing.
        layer.Remote = command => command.Contains("rm -f", StringComparison.Ordinal) ? "tmp/out.json\0" : string.Empty;
        var scripted = new FakeStepAgent(async (_, _, cancellationToken) =>
        {
            Directory.CreateDirectory(Path.Combine(setup.Project, "tmp"));
            await File.WriteAllTextAsync(Path.Combine(setup.Project, "tmp", "out.json"), "{}", cancellationToken);
            await WorkspaceTools.EditFileAsync("src/shop.ts", "hours = 0;", "hours = 1;", null, cancellationToken);
            return "Done.";
        });

        await EditCheckRunner(scripted, new EditCheckScript(EditCheckPassing).Answer, workers, setup).RunPlanAsync(setup.Plan.Id, default).WaitAsync(EditCheckTimeLimit);

        PlanRecord after = Store.Get(setup.Plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.False(File.Exists(Path.Combine(setup.Project, "tmp", "out.json")));
        string[] removals = [.. layer.RemoteCommands.Where(command => command.Contains("rm -f", StringComparison.Ordinal))];
        string removal = Assert.Single(removals);
        Assert.Contains("'tmp/out.json'", removal, StringComparison.Ordinal);
        Assert.Contains(after.Events!, runEvent => runEvent.Kind == RunEventKind.LeftoversRemoved &&
            runEvent.ChangedFiles?.Contains("tmp/out.json", StringComparer.Ordinal) == true);
    }
}
