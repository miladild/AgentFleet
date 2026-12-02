namespace AgentFleet.Tests;

public sealed partial class PlanRunnerTests
{
    // The recovery of a worker with nothing to recover: no changed files, nothing to apply, no conflicts.
    private static readonly WorkerWorkspaceRecoveryAnalysis NothingToRecover = new([], [], []);

    private static FakeWorkerWorkspaceManager CleanWorkspaces() => new(NothingToRecover);

    // A git project committed in its state before the step: src/limit.cs holds the old code and there are no tests yet.
    private static string NewGitProject()
    {
        string project = NewFolderProject();
        TestGit.Init(project);
        TestGit.CommitAll(project, "start");
        return project;
    }

    // A project folder with the old code in src/limit.cs and no git repository.
    private static string NewFolderProject()
    {
        string project = ScratchPaths.Unique("fleet-failfirst-run-");
        Directory.CreateDirectory(Path.Combine(project, "src"));
        File.WriteAllText(Path.Combine(project, "src", "limit.cs"), "old code\n");
        return project;
    }

    // A worker plan on the same fake worker as the sync tests, with each step given the worker.
    private (PlanRecord Plan, FleetOptions Options, FleetHealthMonitor Health) WorkerPlan(string project, params PlanStepInput[] steps)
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
    private static void WriteProjectFile(string project, string relative, string content)
    {
        string path = Path.Combine(project, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }
}
