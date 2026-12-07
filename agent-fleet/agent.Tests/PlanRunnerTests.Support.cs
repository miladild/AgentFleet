namespace AgentFleet.Tests;

public abstract partial class PlanRunnerTestBase
{
    // Output of a test run that fails one test, shared by the test-first and frozen-test areas.
    internal const string TestsFailOutput = "Exit code: 1\n  Failed Limits.rejects_zero [1 ms]\nFailed! - Failed: 1, Passed: 0, Skipped: 0, Total: 1";

    // The recovery of a worker with nothing to recover: no changed files, nothing to apply, no conflicts.
    internal static readonly WorkerWorkspaceRecoveryAnalysis NothingToRecover = new([], [], []);

    internal static FakeWorkerWorkspaceManager CleanWorkspaces() => new(NothingToRecover);

    // A git project committed in its state before the step: src/limit.cs holds the old code and there are no tests yet.
    internal static string NewGitProject() => ScratchProject.NewGitProject();

    // A project folder with the old code in src/limit.cs and no git repository.
    internal static string NewFolderProject() => ScratchProject.NewFolderProject();

    // A worker plan on the same fake worker as the sync tests, with each step given the worker.
    internal (PlanRecord Plan, FleetOptions Options, FleetHealthMonitor Health) WorkerPlan(string project, params PlanStepInput[] steps)
    {
        var worker = new FleetNodeConfig("worker-a", "http://worker.example.test/v1", "m", "worker", "standard",
            Workspace: new FleetWorkerWorkspaceConfig("worker.example.test", "worker", "C:/fleet-test/worker-key.pem",
                "SHA256:synthetic-host-key", "/tmp/fleet-test/workspaces", "linux"));
        FleetOptions options = OptionsWithNodes(worker);
        var health = new FleetHealthMonitor(options, TestHttpClientFactory.Healthy());
        PlanRecord plan = NewPlan(steps);
        plan = Store.Update(plan.Id, current => current with { WorkingDirectory = project })!;
        for (int id = 1; id <= steps.Length; id++)
        {
            plan = Store.SelectMachine(plan.Id, id, "worker-a", out string? selectionError)!;
            Assert.Null(selectionError);
        }

        plan = Store.Approve(plan.Id, autoRetries: 0)!;
        return (plan, options, health);
    }

    // Writes a file under the project folder, creating its folder first. The path uses forward slashes.
    internal static void WriteProjectFile(string project, string relative, string content)
    {
        string path = Path.Combine(project, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }
}
