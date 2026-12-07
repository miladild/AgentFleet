namespace AgentFleet.Tests;

// Runner-level: a passing step that left scratch files has them removed in the worker's copy too, in one remote command, as well as
// on the hub, so they cannot come back with the next sync.
public sealed partial class PlanRunnerTestsWorkerScratch : PlanRunnerTestBase
{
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
