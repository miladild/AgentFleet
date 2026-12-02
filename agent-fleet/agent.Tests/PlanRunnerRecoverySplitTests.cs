namespace AgentFleet.Tests;

// Characterization tests for the recovery paths of an interrupted worker step that had no test of their own.
public sealed partial class PlanRunnerTests
{
    private sealed class ResumeFailsManager : IWorkerWorkspaceManager
    {
        public Task<IWorkerWorkspaceSession> StageAsync(PlanRecord plan, PlanStep step, string machine, CancellationToken cancellationToken) =>
            Task.FromException<IWorkerWorkspaceSession>(new NotSupportedException("No staging in these tests."));

        public Task<WorkerWorkspaceResume> ResumeInterruptedAsync(PlanRecord plan, PlanStep step, WorkerWorkspaceBaseline baseline,
            CancellationToken cancellationToken) =>
            Task.FromException<WorkerWorkspaceResume>(new InvalidOperationException("Synthetic resume failure."));
    }

    private PlanRunner TestFirstRunner(IStepAgent agent, IWorkerWorkspaceManager workspaces) =>
        new PlanRunnerBuilder(Store).WithAgent(agent).WithChecks(Pass).WithWorkers(workspaces).WithoutDelays()
            .WithTestFirst(TestFirstMode.On).Build();

    [Fact]
    public async Task An_interrupted_tests_step_is_blocked_for_review_without_resuming_the_workspace()
    {
        PlanRecord plan = InterruptedWorkerPlan(out _);
        Store.Update(plan.Id, current => current with { Steps = current.Steps.Select(step => step with { Kind = "tests" }).ToList() });
        var workspaces = new FakeWorkerWorkspaceManager(NothingToRecover);
        FakeStepAgent agent = FakeStepAgent.Replying();

        await TestFirstRunner(agent, workspaces).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.Empty(agent.Calls);
        Assert.Equal(0, workspaces.ResumeCalls);
        Assert.Contains("was interrupted while writing tests", after.Steps[0].Note, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_interrupted_worker_whose_saved_baseline_is_gone_is_blocked_without_resuming_the_workspace()
    {
        PlanRecord plan = InterruptedWorkerPlan(out _);
        Store.DeleteWorkerBaseline(plan.Id, 1, 1);
        var workspaces = new FakeWorkerWorkspaceManager(new WorkerWorkspaceRecoveryAnalysis(["a.cs"], ["a.cs"], []));
        FakeStepAgent agent = FakeStepAgent.Replying();

        await Runner(agent, Pass, workerWorkspaces: workspaces).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.Empty(agent.Calls);
        Assert.Equal(0, workspaces.ResumeCalls);
        Assert.Contains("before its staged baseline could be read", after.Steps[0].Note, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_interrupted_worker_whose_resume_throws_is_blocked_with_its_workspace_preserved()
    {
        PlanRecord plan = InterruptedWorkerPlan(out _);
        FakeStepAgent agent = FakeStepAgent.Replying();

        await Runner(agent, Pass, workerWorkspaces: new ResumeFailsManager()).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.Empty(agent.Calls);
        Assert.Contains("worker recovery could not compare its staged files (InvalidOperationException: Synthetic resume failure.)", after.Steps[0].Note, StringComparison.Ordinal);
        Assert.Contains("The workspace was preserved for review.", after.Steps[0].Note, StringComparison.Ordinal);
        Assert.DoesNotContain(after.Events!, runEvent => runEvent.Kind == RunEventKind.WorkspaceReconciled);
    }

    [Fact]
    public async Task A_recovered_check_that_fails_on_a_safe_step_is_retried_and_then_passes()
    {
        PlanRecord plan = InterruptedWorkerPlan(out _);
        var workspaces = new FakeWorkerWorkspaceManager(new WorkerWorkspaceRecoveryAnalysis(["a.cs"], ["a.cs"], []));
        FakeStepAgent agent = FakeStepAgent.Replying();
        int checks = 0;

        await Runner(agent, command => command == "dotnet build" && checks++ == 0 ? Fail(command) : Pass(command), workerWorkspaces: workspaces)
            .RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Single(agent.Calls);
        Assert.Contains(after.Events!, runEvent => runEvent.Kind is RunEventKind.CheckFailed or RunEventKind.FinalValidationFailed && runEvent.Attempt == 1);
        Assert.Contains(after.Events!, runEvent => runEvent.Kind is RunEventKind.CheckPassed or RunEventKind.FinalValidationPassed);
    }

    [Fact]
    public async Task A_recovered_check_blocked_by_the_environment_stops_the_retries_and_keeps_the_check_output()
    {
        PlanRecord plan = InterruptedWorkerPlan(out _);
        var workspaces = new FakeWorkerWorkspaceManager(new WorkerWorkspaceRecoveryAnalysis(["a.cs"], ["a.cs"], []));
        FakeStepAgent agent = FakeStepAgent.Replying();

        await Runner(agent, command => command == "dotnet build"
                ? "Exit code: 1\n--- stdout ---\nNo compatible .NET SDK was found."
                : Pass(command), workerWorkspaces: workspaces)
            .RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.Empty(agent.Calls);
        Assert.Contains("Environment issue:", after.Steps[0].Note, StringComparison.Ordinal);
        Assert.Contains("Automatic retries stopped", after.Steps[0].Note, StringComparison.Ordinal);
        Assert.Contains("No compatible .NET SDK was found.", after.Steps[0].Note, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_recovered_worker_whose_verification_throws_keeps_the_workspace_for_review()
    {
        PlanRecord plan = InterruptedWorkerPlan(out _);
        var workspaces = new FakeWorkerWorkspaceManager(new WorkerWorkspaceRecoveryAnalysis(["a.cs"], ["a.cs"], []))
        {
            SyncFailure = new InvalidOperationException("Synthetic sync failure."),
            SyncFailures = 1
        };
        FakeStepAgent agent = FakeStepAgent.Replying();

        await Runner(agent, Pass, workerWorkspaces: workspaces).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.Empty(agent.Calls);
        Assert.Contains("restart verification failed (InvalidOperationException: Synthetic sync failure.)", after.Steps[0].Note, StringComparison.Ordinal);
        Assert.Contains("The workspace was preserved for review.", after.Steps[0].Note, StringComparison.Ordinal);
    }
}
