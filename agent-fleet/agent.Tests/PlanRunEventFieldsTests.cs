namespace AgentFleet.Tests;

public sealed class PlanRunEventFieldsTests : PlanTestBase
{
    // Pins what the store writes for an event with every field set: the detail and the check texts are cut to their limits,
    // the changed files are capped, and the time is stamped. These are the values the long parameter list wrote before it was removed.
    [Fact]
    public void A_builder_event_with_every_field_is_written_with_each_field_as_given_and_its_bounds_applied()
    {
        PlanRecord plan = Store.Approve(NewPlan(Step("one")).Id, review: PlanSecondOpinion.Off)!;
        List<string> changed = Enumerable.Range(1, 14).Select(index => $"src/File{index}.cs").ToList();
        string detail = new string('d', FleetPlanStore.MaxEventDetailCharacters + 300);
        string checkBefore = new string('b', 700);

        Store.AddEvent(plan.Id, RunEvents.ForStep(1, 2, "standard", RunEventKind.CheckFailed, detail) with
        {
            Node = "worker-a",
            ModelNode = "hub",
            WorkspaceNode = "worker-b",
            FailureClass = "Parked",
            FailureSignature = "environment",
            FailureSignatureSize = 3,
            FilesChanged = 4,
            ToolCalls = 5,
            EditToolCalled = true,
            Rung = 2,
            Round = 3,
            ChangedFiles = changed,
            DurationSeconds = 6,
            CheckBefore = checkBefore,
            CheckAfter = "after",
            Model = "model-a",
            ContextCeiling = 4096,
            LoopGuardNotes = 7,
            OutcomeClass = "time-limit",
            Seconds = 31.5,
        });

        PlanRunEvent written = Store.Get(plan.Id)!.Events!.Single();
        Assert.True(written.AtUtc > DateTimeOffset.UtcNow.AddMinutes(-1));
        Assert.Equal(1, written.StepId);
        Assert.Equal(2, written.Attempt);
        Assert.Equal(RunEventKind.CheckFailed, written.Kind);
        Assert.Equal("standard", written.Tier);
        Assert.Equal("worker-a", written.Node);
        Assert.Equal(FleetPlanStore.MaxEventDetailCharacters, written.Detail.Length - 3);
        Assert.Equal("hub", written.ModelNode);
        Assert.Equal("worker-b", written.WorkspaceNode);
        Assert.Equal("Parked", written.FailureClass);
        Assert.Equal("environment", written.FailureSignature);
        Assert.Equal(3, written.FailureSignatureSize);
        Assert.Equal(4, written.FilesChanged);
        Assert.Equal(5, written.ToolCalls);
        Assert.True(written.EditToolCalled);
        Assert.Equal(2, written.Rung);
        Assert.Equal(3, written.Round);
        Assert.Equal(changed.Take(FleetPlanStore.MaxChangedFilesPerEvent), written.ChangedFiles);
        Assert.Equal(6, written.DurationSeconds);
        Assert.Equal(checkBefore[..600] + "...", written.CheckBefore);
        Assert.Equal("after", written.CheckAfter);
        Assert.Equal("model-a", written.Model);
        Assert.Equal(4096, written.ContextCeiling);
        Assert.Equal(7, written.LoopGuardNotes);
        Assert.Equal("time-limit", written.OutcomeClass);
        Assert.Equal(31.5, written.Seconds);
    }

    [Fact]
    public void A_plan_event_is_written_with_no_step_attempt_or_tier_and_the_detail_as_given()
    {
        PlanRecord plan = Store.Approve(NewPlan(Step("one")).Id, review: PlanSecondOpinion.Off)!;

        Store.AddEvent(plan.Id, RunEvents.ForPlan(RunEventKind.PlanDone, "Every step passed."));

        PlanRunEvent written = Store.Get(plan.Id)!.Events!.Single();
        Assert.Null(written.StepId);
        Assert.Null(written.Attempt);
        Assert.Null(written.Tier);
        Assert.Null(written.Node);
        Assert.Equal(RunEventKind.PlanDone, written.Kind);
        Assert.Equal("Every step passed.", written.Detail);
    }

    [Fact]
    public void A_parked_step_event_keeps_the_parked_failure_class_and_the_cause_as_its_signature()
    {
        PlanRecord plan = Store.Approve(NewPlan(Step("one", tier: "light")).Id, review: PlanSecondOpinion.Off)!;
        PlanStep step = plan.Steps.Single();

        Store.AddEvent(plan.Id, RunEvents.ParkedStep(step with { Machine = "worker-a" }, "Parked for review.", "environment"));

        PlanRunEvent written = Store.Get(plan.Id)!.Events!.Single();
        Assert.Equal(RunEventKind.StepParked, written.Kind);
        Assert.Equal(step.Id, written.StepId);
        Assert.Null(written.Attempt);
        Assert.Equal("light", written.Tier);
        Assert.Equal("Parked for review.", written.Detail);
        Assert.Equal("worker-a", written.WorkspaceNode);
        Assert.Equal("Parked", written.FailureClass);
        Assert.Equal("environment", written.FailureSignature);
    }

    // Pins the node fields of a step round's run-log event when the model has no machine of its own: the node is the workspace's
    // worker (the node is the model's machine, else the workspace's), while the model node stays empty.
    [Fact]
    public void A_round_event_with_no_model_node_logs_the_workspace_worker_as_its_node_and_workspace_node()
    {
        PlanRecord plan = NewPlan(Step("build the feature"));
        var scope = new StepEventScope(plan.Id, plan.Steps[0].Id, 2, "standard", ModelNode: null, WorkspaceNode: "worker-a", Rung: 1, Round: 1);
        new StepRoundLog(Store).Record(scope, RunEventKind.RecoveryRouted, "Worker staging failed before model tools or edits.");

        PlanRunEvent logged = Assert.Single(Store.Get(plan.Id)!.Events!, runEvent => runEvent.Kind == RunEventKind.RecoveryRouted);
        Assert.Equal(plan.Steps[0].Id, logged.StepId);
        Assert.Equal(2, logged.Attempt);
        Assert.Equal("standard", logged.Tier);
        Assert.Equal("worker-a", logged.Node);
        Assert.Null(logged.ModelNode);
        Assert.Equal("worker-a", logged.WorkspaceNode);
        Assert.Equal(1, logged.Rung);
        Assert.Equal(1, logged.Round);
    }
}
