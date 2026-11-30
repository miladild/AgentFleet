using System.Reflection;

namespace AgentFleet.Tests;

// Pins the node fields of a step round's run-log event when the model has no machine of its own: the node is the workspace's
// worker (the node is the model's machine, else the workspace's), while the model node stays empty.
public sealed partial class PlanRunnerTests
{
    [Fact]
    public void A_round_event_with_no_model_node_logs_the_workspace_worker_as_its_node_and_workspace_node()
    {
        PlanRecord plan = NewPlan(Step("build the feature"));
        PlanRunner runner = Runner(Agent(), Pass);
        var scope = new StepEventScope(plan.Id, plan.Steps[0].Id, 2, "standard", ModelNode: null, WorkspaceNode: "worker-a", Rung: 1, Round: 1);
        MethodInfo record = typeof(PlanRunner).GetMethod("Record", BindingFlags.Instance | BindingFlags.NonPublic)!;

        record.Invoke(runner, [scope, RunEventKind.RecoveryRouted, "Worker staging failed before model tools or edits.", null]);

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
