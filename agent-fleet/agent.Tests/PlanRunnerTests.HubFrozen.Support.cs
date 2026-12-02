using System.Text;
using System.Security.Cryptography;

namespace AgentFleet.Tests;

public sealed partial class PlanRunnerTests
{
// Runner-level tests of frozen test files on the hub: a step that runs without a worker workspace gets the same refusal and the same
// restore as a worker step, the hub copy is healed before a worker is staged, and the accepted bytes are kept in the plan's storage.
// Every runner test here runs under a time limit, and each fake model stops answering after a fixed number of calls.

    private static readonly TimeSpan HubFrozenTimeLimit = TimeSpan.FromSeconds(60);
    private const int HubFrozenCallLimit = 30;
    private const string AcceptedTestText = "public class LimitTests { }\n";
    private const string ChangedTestText = "public class LimitTests { /* changed by a command */ }\n";

    private static string Sha256Hex(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    // A plan that runs in the hub's project folder, with no worker workspace.
    private PlanRecord HubPlan(string project, params PlanStepInput[] steps)
    {
        PlanRecord plan = NewPlan(steps);
        plan = Store.Update(plan.Id, current => current with { WorkingDirectory = project })!;
        return Store.Approve(plan.Id, autoRetries: 0)!;
    }

    private PlanRunner HubFrozenRunner(IStepAgent agent, Func<string, string> run, IWorkerWorkspaceManager? workspaces = null,
        bool enabled = true, FleetOptions? options = null, FleetHealthMonitor? health = null) =>
        new PlanRunnerBuilder(Store).WithAgent(agent)
            .WithTools(new PlanTools(Store, Valid, (command, directory, token) => command.StartsWith("git ", StringComparison.Ordinal)
                ? FailFirstTests.RunShell(command, directory, token) : Task.FromResult(run(command))))
            .WithFleetOptions(options).WithHealthMonitor(health).WithWorkers(workspaces).WithoutDelays()
            .WithRoundsPerRung(2).WithFailFirst(FailFirstMode.Off).WithTestFirst(enabled ? TestFirstMode.On : TestFirstMode.Off).Build();

    // A stand-in for the model that stops after a fixed number of calls, so a loop cannot run for ever.
    private static FakeStepAgent CappedAgent(Func<int, Task<string>> reply)
    {
        int calls = 0;
        return new FakeStepAgent((_, _, _) => calls++ < HubFrozenCallLimit ? reply(calls - 1) : Task.FromResult("Done."));
    }

    // Passes the wrapped manager's calls on, and reports the hub copy of the given file as it is when the worker is staged.
    private sealed class StagingProbe(IWorkerWorkspaceManager inner, Action onStage) : IWorkerWorkspaceManager
    {
        public async Task<IWorkerWorkspaceSession> StageAsync(PlanRecord plan, PlanStep step, string machine, CancellationToken cancellationToken)
        {
            onStage();
            return await inner.StageAsync(plan, step, machine, cancellationToken);
        }

        public Task<WorkerWorkspaceResume> ResumeInterruptedAsync(PlanRecord plan, PlanStep step, WorkerWorkspaceBaseline baseline,
            CancellationToken cancellationToken) => inner.ResumeInterruptedAsync(plan, step, baseline, cancellationToken);

        public Task<FailFirstCheckResult> RunScratchCheckAsync(ScratchCheckTarget target, IWorkerWorkspaceSession workspace,
            IReadOnlyDictionary<string, byte[]?> overlay, string command, CancellationToken cancellationToken) =>
            inner.RunScratchCheckAsync(target, workspace, overlay, command, cancellationToken);
    }

    private static string WriteAndReturn(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return "Done.";
    }

    private static string WriteAndReturn(string project, string relative, string content) => WriteAndReturn(Path.Combine(project, relative.Replace('/', Path.DirectorySeparatorChar)), content);

    private static string DeleteAndReturn(string path)
    {
        File.Delete(path);
        return "Done.";
    }
}
