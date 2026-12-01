using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

// The run log is capped, but the events a step's open decisions read (its automatic retries, its repair rung) must survive
// the cap while the step is still open. These drive the real store and the real decision code over a long log.
public sealed class RunLogRetentionTests : PlanTestBase
{
    private PlanRecord TwoStepPlan() => Store.Approve(NewPlan(Step("open"), Step("done")).Id, autoRetries: 2)!;

    // Step 2 is finished, so its events are the ones the cap may drop; step 1 stays open.
    private void FinishSecondStep(string planId)
    {
        Store.Update(planId, plan => plan.WithStep(2, step => step with { Status = StepStatus.Done }));
    }

    private void AddFinishedStepEvents(string planId, int count)
    {
        for (int index = 0; index < count; index++)
        {
            Store.AddEvent(planId, 2, 1, RunEventKind.AttemptEnded, detail: "filler " + index);
        }
    }

    [Fact]
    public void An_open_step_keeps_its_automatic_retries_when_a_long_log_is_trimmed()
    {
        PlanRecord plan = TwoStepPlan();
        Store.RetryStepAutomatically(plan.Id, 1, "retry 1 of 2");
        Store.RetryStepAutomatically(plan.Id, 1, "retry 2 of 2");
        FinishSecondStep(plan.Id);
        AddFinishedStepEvents(plan.Id, FleetPlanStore.MaxEvents + 50);

        var parking = new StepParking(Store, NullLogger.Instance, new PlanRunnerServices(), new PlanRunnerClock(),
            new PlanRunContexts(Store, null), new PlanRunnerOptions());
        PlanRecord latest = Store.Get(plan.Id)!;
        parking.ParkStep(latest, latest.Steps[0], "Parked for the test.", ParkCause.CheckKeptFailing);

        PlanRecord after = Store.Get(plan.Id)!;
        string[] retries = after.Events!
            .Where(e => e.Kind == RunEventKind.StepRetried && e.StepId == 1 && e.FailureClass == FleetPlanStore.AutoRetryClass)
            .Select(e => e.Detail).ToArray();
        Assert.Equal(new[] { "retry 1 of 2", "retry 2 of 2" }, retries);
        Assert.Equal(StepStatus.Parked, after.Steps[0].Status);
    }

    [Fact]
    public void An_open_step_keeps_its_repair_rung_when_a_long_log_is_trimmed()
    {
        PlanRecord plan = TwoStepPlan();
        // The first event of a log is always kept, so the rung change comes after one.
        Store.AddEvent(plan.Id, null, null, RunEventKind.RunStarted, detail: "started");
        Store.AddEvent(plan.Id, 1, 1, RunEventKind.RungChanged, rung: 2, detail: "moved to rung 2");
        FinishSecondStep(plan.Id);
        AddFinishedStepEvents(plan.Id, FleetPlanStore.MaxEvents + 50);

        RepairPosition position = RepairLadder.PositionFrom(Store.StepEventsSinceRetry(plan.Id, 1));

        Assert.Equal(2, position.Rung);
    }

    [Fact]
    public void A_plan_file_saved_at_the_cap_loads_takes_a_new_event_and_keeps_working()
    {
        PlanRecord plan = NewPlan(Step("only"));
        for (int index = 0; index < FleetPlanStore.MaxEvents; index++)
        {
            Store.AddEvent(plan.Id, null, null, RunEventKind.AttemptEnded, detail: "line " + index);
        }
        string? firstDetail = Store.Get(plan.Id)!.Events![0].Detail;

        var reopened = new FleetPlanStore(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["FLEET_PLANS_DIR"] = PlansDirectory })
            .Build());
        Assert.Equal(FleetPlanStore.MaxEvents, reopened.Get(plan.Id)!.Events!.Count);

        PlanRecord? updated = reopened.AddEvent(plan.Id, null, null, RunEventKind.AttemptEnded, detail: "newest");

        Assert.NotNull(updated);
        Assert.Equal(FleetPlanStore.MaxEvents, updated.Events!.Count);
        Assert.Equal(firstDetail, updated.Events[0].Detail);
        Assert.Equal("newest", updated.Events[^1].Detail);
    }
}
