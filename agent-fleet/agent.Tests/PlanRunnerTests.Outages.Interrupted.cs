namespace AgentFleet.Tests;

public sealed partial class PlanRunnerTestsOutages : PlanRunnerTestBase
{
    [Fact]
    public async Task An_interrupted_worker_without_its_saved_baseline_blocks_without_replaying()
    {
        PlanRecord plan = ApprovedPlan(Step("interrupted worker"));
        Store.Update(plan.Id, current => current with
        {
            Status = PlanStatus.Running,
            Steps = current.Steps.Select(step => step with { Status = StepStatus.Running, Attempts = 1 }).ToList()
        });
        Store.AddEvent(plan.Id,
            RunEvents.ForStep(1, 1, "standard", RunEventKind.WorkspaceStaged, "Staged the project on this worker.")
                with { Node = "worker-a", ModelNode = "worker-a", WorkspaceNode = "worker-a" });
        FakeStepAgent agent = FakeStepAgent.Replying();

        await Runner(agent, Pass).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.Empty(agent.Calls);
        Assert.Contains("without a recoverable staged baseline", after.Steps[0].Note);
    }

    [Fact]
    public async Task A_reconciled_worker_snapshot_does_not_need_its_deleted_baseline_after_restart()
    {
        PlanRecord plan = ApprovedPlan(Step("reconciled worker"));
        Store.Update(plan.Id, current => current with
        {
            Status = PlanStatus.Running,
            Steps = current.Steps.Select(step => step with { Status = StepStatus.Running, Attempts = 1 }).ToList()
        });
        Store.AddEvent(plan.Id,
            RunEvents.ForStep(1, 1, "standard", RunEventKind.WorkspaceStaged, "Staged the project on this worker.")
                with { Node = "worker-a", ModelNode = "worker-a", WorkspaceNode = "worker-a" });
        Store.AddEvent(plan.Id,
            RunEvents.ForStep(1, 1, "standard", RunEventKind.WorkspaceReconciled, "The snapshot was compared with the hub and safely re-staged.")
                with { Node = "worker-a", ModelNode = "worker-a", WorkspaceNode = "worker-a" });
        FakeStepAgent agent = FakeStepAgent.Replying();

        await Runner(agent, Pass).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Single(agent.Calls);
        Assert.Contains(after.Events!, runEvent => runEvent.Kind == RunEventKind.AttemptStarted && runEvent.Attempt == 2);
    }

    [Fact]
    public async Task Restart_with_unchanged_worker_files_replays_the_same_attempt()
    {
        PlanRecord plan = InterruptedWorkerPlan(out _);
        var recovery = NothingToRecover;
        var workspaces = new FakeWorkerWorkspaceManager(recovery);
        FakeStepAgent agent = FakeStepAgent.Replying();

        await Runner(agent, Pass, workerWorkspaces: workspaces).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal(1, after.Steps[0].Attempts);
        Assert.Equal(1, workspaces.ResumeCalls);
        Assert.Contains(after.Events!, runEvent => runEvent.Kind == RunEventKind.WorkspaceReconciled && runEvent.Detail.Contains("match their saved staged baseline", StringComparison.Ordinal));
        Assert.Contains(after.Events!, runEvent => runEvent.Kind == RunEventKind.WorkspaceStaged && runEvent.Attempt == 1);
        Assert.Single(agent.Calls);
    }

    [Fact]
    public async Task Restart_with_safe_worker_edits_runs_the_check_without_another_model_call()
    {
        PlanRecord plan = InterruptedWorkerPlan(out _);
        var recovery = new WorkerWorkspaceRecoveryAnalysis(["a.cs"], ["a.cs"], []);
        var workspaces = new FakeWorkerWorkspaceManager(recovery);
        FakeStepAgent agent = FakeStepAgent.Replying();
        int checks = 0;

        await Runner(agent, command => { if (command == "dotnet build") checks++; return Pass(command); }, workerWorkspaces: workspaces)
            .RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.True(after.Status == PlanStatus.Done, string.Join(Environment.NewLine, after.Events!.Select(runEvent => $"{runEvent.Kind}: {runEvent.Detail}")));
        Assert.Equal(1, after.Steps[0].Attempts);
        Assert.Equal(1, checks);
        Assert.Empty(agent.Calls);
        Assert.Contains(after.Events!, runEvent => runEvent.Kind == RunEventKind.WorkspaceReconciled && runEvent.Detail.Contains("a.cs", StringComparison.Ordinal));
        Assert.Contains(after.Events!, runEvent => runEvent.Kind == RunEventKind.CheckPassed && runEvent.Attempt == 1);
    }

    [Fact]
    public async Task Restart_with_conflicting_worker_edits_blocks_without_running_the_check()
    {
        PlanRecord plan = InterruptedWorkerPlan(out _);
        var recovery = new WorkerWorkspaceRecoveryAnalysis(["a.cs"], [], ["a.cs"]);
        var workspaces = new FakeWorkerWorkspaceManager(recovery);
        FakeStepAgent agent = FakeStepAgent.Replying();
        int checks = 0;

        await Runner(agent, command => { if (command == "dotnet build") checks++; return Pass(command); }, workerWorkspaces: workspaces)
            .RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.Equal(1, workspaces.ResumeCalls);
        Assert.Equal(0, checks);
        Assert.Empty(agent.Calls);
        Assert.Contains("a.cs", after.Steps[0].Note);
        Assert.Contains("Nothing was overwritten", after.Steps[0].Note);
    }
}
