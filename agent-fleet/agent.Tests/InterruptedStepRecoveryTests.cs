namespace AgentFleet.Tests;

// Characterization of what the runner does with a step that a backend restart interrupted on a worker: the worker edits are
// reconciled against the staged baseline, the recovered edits are checked as a round of the step, and the plan is blocked when
// the step cannot safely be carried on. These tests pin the current behaviour; they do not say it is the intended design.
public sealed class InterruptedStepRecoveryTests : PlanTestBase
{
    private PlanRunner RunnerFor(IStepAgent agent, Func<string, string> verify, FakeWorkerWorkspaceManager workspaces, bool testFirst = false) =>
        new PlanRunnerBuilder(Store).WithAgent(agent).WithChecks(verify).WithWorkers(workspaces).WithoutDelays()
            .WithTestFirst(testFirst ? TestFirstMode.On : TestFirstMode.Off).Build();

    // A plan approved on one worker whose first step was running when the backend stopped. The first step has its saved
    // baseline and a staged workspace event, and no synced or reconciled event after it.
    private PlanRecord InterruptedFirstStepPlan(PlanStepInput first, params PlanStepInput[] rest)
    {
        PlanRecord plan = NewPlan([first, .. rest]);
        foreach (PlanStep step in plan.Steps)
        {
            plan = Store.SelectMachine(plan.Id, step.Id, "worker-a", out string? selectionError)!;
            Assert.Null(selectionError);
        }

        plan = Store.Approve(plan.Id, autoRetries: 0)!;
        Store.Update(plan.Id, current => current with
        {
            Status = PlanStatus.Running,
            Steps = current.Steps.Select(step => step.Id == 1 ? step with { Status = StepStatus.Running, Attempts = 1 } : step).ToList()
        });
        Store.SaveWorkerBaseline(plan.Id, 1, 1, "worker-a", new Dictionary<string, string> { ["a.cs"] = "baseline" });
        Store.AddEvent(plan.Id,
            RunEvents.ForStep(1, 1, "standard", RunEventKind.AttemptStarted, "Interrupted attempt.")
                with { Node = "worker-a", ModelNode = "worker-a", WorkspaceNode = "worker-a" });
        Store.AddEvent(plan.Id,
            RunEvents.ForStep(1, 1, "standard", RunEventKind.WorkspaceStaged, "Staged the project.")
                with { Node = "worker-a", ModelNode = "worker-a", WorkspaceNode = "worker-a" });
        return Store.Get(plan.Id)!;
    }

    [Fact]
    public async Task A_test_writing_step_interrupted_on_a_worker_is_blocked_without_reading_the_worker_files()
    {
        PlanRecord plan = InterruptedFirstStepPlan(
            new PlanStepInput("write the tests", "detail", ["tests/a.cs"], "dotnet test", "standard", RetrySafe: true, Kind: "tests"));
        var workspaces = new FakeWorkerWorkspaceManager(new WorkerWorkspaceRecoveryAnalysis([], [], []));
        FakeStepAgent agent = FakeStepAgent.Replying();

        await RunnerFor(agent, TestDoubles.Pass, workspaces, testFirst: true).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.Equal(0, workspaces.ResumeCalls);
        Assert.Empty(agent.Calls);
        Assert.Contains("original change baseline is unavailable", after.Steps[0].Note, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Recovered_edits_that_pass_the_final_check_finish_the_plan_and_drop_the_saved_baseline()
    {
        PlanRecord plan = InterruptedFirstStepPlan(new PlanStepInput("finish the change", "detail", ["a.cs"], "dotnet build", "standard", RetrySafe: true));
        var workspaces = new FakeWorkerWorkspaceManager(new WorkerWorkspaceRecoveryAnalysis(["a.cs"], ["a.cs"], []));
        FakeStepAgent agent = FakeStepAgent.Replying();

        await RunnerFor(agent, TestDoubles.Pass, workspaces).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Empty(agent.Calls);
        Assert.Null(Store.GetWorkerBaseline(plan.Id, 1, 1));
        Assert.Contains(after.Events!, runEvent => runEvent.Kind == RunEventKind.WorkspaceSynced && runEvent.StepId == 1);
        Assert.Contains(after.Events!, runEvent => runEvent.Kind == RunEventKind.FinalValidationStarted && runEvent.StepId == 1);
        Assert.Contains(after.Events!, runEvent => runEvent.Kind == RunEventKind.FinalValidationPassed && runEvent.StepId == 1);
        Assert.Contains(after.Events!, runEvent => runEvent.Kind == RunEventKind.StepDone && runEvent.StepId == 1);
    }

    [Fact]
    public async Task Recovered_edits_that_pass_the_check_of_an_earlier_step_only_record_a_passed_check_and_run_on()
    {
        PlanRecord plan = InterruptedFirstStepPlan(
            new PlanStepInput("first change", "detail", ["a.cs"], "dotnet build", "standard", RetrySafe: true),
            Step("second change"));
        var workspaces = new FakeWorkerWorkspaceManager(new WorkerWorkspaceRecoveryAnalysis(["a.cs"], ["a.cs"], []));
        FakeStepAgent agent = FakeStepAgent.Replying();

        await RunnerFor(agent, TestDoubles.Pass, workspaces).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        // Only the second step went to the agent; the first was finished from the recovered edits.
        Assert.Single(agent.Calls);
        Assert.DoesNotContain(after.Events!, runEvent => runEvent.Kind == RunEventKind.FinalValidationStarted && runEvent.StepId == 1);
        Assert.Contains(after.Events!, runEvent => runEvent.Kind == RunEventKind.CheckPassed && runEvent.StepId == 1 &&
            runEvent.Detail.Contains("passed after worker recovery", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Recovered_edits_that_fail_the_check_are_queued_for_another_attempt_when_the_step_is_safe_to_replay()
    {
        PlanRecord plan = InterruptedFirstStepPlan(new PlanStepInput("finish the change", "detail", ["a.cs"], "dotnet build", "standard", RetrySafe: true));
        var workspaces = new FakeWorkerWorkspaceManager(new WorkerWorkspaceRecoveryAnalysis(["a.cs"], ["a.cs"], []));
        FakeStepAgent agent = FakeStepAgent.Replying();
        int checks = 0;

        // The check on the recovered edits fails once; the retry's check passes.
        await RunnerFor(agent, command => ++checks == 1 ? TestDoubles.FailCompile(command) : TestDoubles.Pass(command), workspaces).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Single(agent.Calls);
        Assert.Contains(after.Events!, runEvent => runEvent.Kind == RunEventKind.FinalValidationFailed && runEvent.StepId == 1 && runEvent.Attempt == 1);
    }

    [Fact]
    public async Task Recovered_edits_that_fail_the_check_block_the_plan_and_keep_the_edits_when_the_step_is_not_safe_to_replay()
    {
        PlanRecord plan = InterruptedFirstStepPlan(new PlanStepInput("finish the change", "detail", ["a.cs"], "dotnet build", "standard", RetrySafe: false));
        var workspaces = new FakeWorkerWorkspaceManager(new WorkerWorkspaceRecoveryAnalysis(["a.cs"], ["a.cs"], []));
        FakeStepAgent agent = FakeStepAgent.Replying();

        await RunnerFor(agent, TestDoubles.FailCompile, workspaces).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.Empty(agent.Calls);
        Assert.Contains(after.Events!, runEvent => runEvent.Kind == RunEventKind.FinalValidationFailed && runEvent.StepId == 1);
        Assert.Contains("not marked safe to replay after restart verification failed", after.Steps[0].Note, StringComparison.Ordinal);
        Assert.Contains("kept for review", after.Steps[0].Note, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Worker_edits_that_conflict_with_the_hub_block_the_plan_before_any_check_runs()
    {
        PlanRecord plan = InterruptedFirstStepPlan(new PlanStepInput("finish the change", "detail", ["a.cs"], "dotnet build", "standard", RetrySafe: false));
        var workspaces = new FakeWorkerWorkspaceManager(new WorkerWorkspaceRecoveryAnalysis(["a.cs", "b.cs"], [], ["b.cs"]));
        FakeStepAgent agent = FakeStepAgent.Replying();
        int checks = 0;

        await RunnerFor(agent, command => { if (command == "dotnet build") checks++; return TestDoubles.Pass(command); }, workspaces).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.Equal(1, workspaces.ResumeCalls);
        Assert.Equal(0, checks);
        Assert.Empty(agent.Calls);
        Assert.Contains("b.cs", after.Steps[0].Note, StringComparison.Ordinal);
        Assert.Contains("Nothing was overwritten", after.Steps[0].Note, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_interrupted_attempt_that_never_staged_its_workspace_is_not_treated_as_interrupted()
    {
        PlanRecord plan = NewPlan(new PlanStepInput("never staged", "detail", ["a.cs"], "dotnet build", "standard", RetrySafe: false));
        plan = Store.SelectMachine(plan.Id, 1, "worker-a", out string? selectionError)!;
        Assert.Null(selectionError);
        plan = Store.Approve(plan.Id, autoRetries: 0)!;
        Store.Update(plan.Id, current => current with
        {
            Status = PlanStatus.Running,
            Steps = current.Steps.Select(step => step with { Status = StepStatus.Running, Attempts = 1 }).ToList()
        });
        Store.AddEvent(plan.Id,
            RunEvents.ForStep(1, 1, "standard", RunEventKind.AttemptStarted, "Attempt that failed before staging.")
                with { Node = "worker-a", ModelNode = "worker-a", WorkspaceNode = "worker-a" });
        Store.AddEvent(plan.Id,
            RunEvents.ForStep(1, 1, "standard", RunEventKind.WorkspaceFailed, "The worker workspace could not be prepared.")
                with { Node = "worker-a", ModelNode = "worker-a", WorkspaceNode = "worker-a" });
        var workspaces = new FakeWorkerWorkspaceManager(new WorkerWorkspaceRecoveryAnalysis([], [], []));
        FakeStepAgent agent = FakeStepAgent.Replying();

        await RunnerFor(agent, TestDoubles.Pass, workspaces).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        // No worker reconcile was needed, and the step ran again instead of being blocked for review.
        Assert.Equal(0, workspaces.ResumeCalls);
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Single(agent.Calls);
    }
}
