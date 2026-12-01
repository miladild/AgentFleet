namespace AgentFleet.Tests;

public sealed class RunLogTrimTests
{
    private static PlanStep Step(int id, string status) =>
        new(id, "step " + id, "detail", [], null, "standard", status, null, 0, null, null);

    private static PlanRunEvent Event(int? stepId, string kind, string detail = "") =>
        new(DateTimeOffset.UnixEpoch, stepId, null, kind, null, null, detail);

    private static PlanRunEvent[] Filler(int stepId, int count, string prefix = "filler") =>
        Enumerable.Range(0, count).Select(index => Event(stepId, RunEventKind.AttemptEnded, prefix + " " + index)).ToArray();

    private static List<PlanRunEvent> Trim(PlanStep[] steps, IEnumerable<PlanRunEvent> events) =>
        RunLogTrim.Trim(steps, events.ToList());

    [Fact]
    public void A_log_within_the_cap_is_kept_whole()
    {
        PlanRunEvent[] events = Filler(1, FleetPlanStore.MaxEvents);

        Assert.Equal(events, Trim([Step(1, StepStatus.Done)], events));
    }

    [Fact]
    public void The_first_event_is_kept_even_when_its_step_is_done()
    {
        PlanRunEvent first = Event(1, RunEventKind.AttemptStarted, "first");
        PlanRunEvent[] events = [first, .. Filler(1, FleetPlanStore.MaxEvents + 10)];

        List<PlanRunEvent> kept = Trim([Step(1, StepStatus.Done)], events);

        Assert.Same(first, kept[0]);
        Assert.Equal(FleetPlanStore.MaxEvents, kept.Count);
    }

    [Fact]
    public void The_newest_plan_level_retry_approval_is_kept_and_older_ones_go()
    {
        PlanRunEvent olderApproval = Event(null, RunEventKind.RetryApproved, "older");
        PlanRunEvent newestApproval = Event(null, RunEventKind.RetryApproved, "newest");
        PlanRunEvent[] events = [Event(null, RunEventKind.RunStarted), olderApproval, .. Filler(2, 300), newestApproval, .. Filler(2, 100)];

        List<PlanRunEvent> kept = Trim([Step(1, StepStatus.Pending), Step(2, StepStatus.Done)], events);

        Assert.Contains(newestApproval, kept);
        Assert.DoesNotContain(olderApproval, kept);
    }

    [Fact]
    public void Each_done_steps_last_step_done_event_is_kept()
    {
        PlanRunEvent lastDoneOfTwo = Event(2, RunEventKind.StepDone, "second");
        PlanRunEvent[] events =
        [
            Event(null, RunEventKind.RunStarted),
            Event(2, RunEventKind.StepDone, "first"),
            .. Filler(2, 200),
            lastDoneOfTwo,
            Event(3, RunEventKind.StepDone, "third"),
            .. Filler(3, 300),
            Event(3, RunEventKind.StepDone, "third again"),
        ];

        List<PlanRunEvent> kept = Trim([Step(1, StepStatus.Pending), Step(2, StepStatus.Done), Step(3, StepStatus.Done)], events);

        Assert.Contains(lastDoneOfTwo, kept);
        Assert.Equal(FleetPlanStore.MaxEvents, kept.Count);
        Assert.Equal(1, kept.Count(runEvent => runEvent.Kind == RunEventKind.StepDone && runEvent.StepId == 2));
    }

    [Fact]
    public void Oldest_droppable_events_go_first_and_the_log_stops_at_the_cap()
    {
        PlanRunEvent[] events = [Event(null, RunEventKind.RunStarted), .. Filler(2, 49), .. Filler(3, 400)];

        List<PlanRunEvent> kept = Trim([Step(1, StepStatus.Pending), Step(2, StepStatus.Done), Step(3, StepStatus.Done)], events);

        Assert.Equal(FleetPlanStore.MaxEvents, kept.Count);
        Assert.Equal(RunEventKind.RunStarted, kept[0].Kind);
        Assert.Equal("filler 1", kept[1].Detail);
        Assert.Equal("filler 399", kept[^1].Detail);
    }

    [Fact]
    public void Nothing_more_is_dropped_once_only_open_steps_are_left()
    {
        PlanRunEvent[] events = [Event(null, RunEventKind.RunStarted), .. Filler(1, 499)];

        List<PlanRunEvent> kept = Trim([Step(1, StepStatus.Running)], events);

        Assert.Equal(500, kept.Count);
    }

    [Fact]
    public void Past_the_hard_ceiling_the_oldest_events_go_whatever_their_step()
    {
        PlanRunEvent first = Event(null, RunEventKind.RunStarted, "first");
        PlanRunEvent[] events = [first, .. Filler(1, FleetPlanStore.HardMaxEvents)];

        List<PlanRunEvent> kept = Trim([Step(1, StepStatus.Running)], events);

        Assert.Equal(FleetPlanStore.HardMaxEvents, kept.Count);
        Assert.Same(first, kept[0]);
        Assert.Equal("filler 1999", kept[^1].Detail);
    }

    [Fact]
    public void Three_open_steps_keep_all_their_events()
    {
        PlanRunEvent[] events = [.. Filler(1, 200, "a"), .. Filler(2, 200, "b"), .. Filler(3, 200, "c")];

        List<PlanRunEvent> kept = Trim([Step(1, StepStatus.Running), Step(2, StepStatus.Parked), Step(3, StepStatus.Pending)], events);

        Assert.Equal(events, kept);
    }

    [Fact]
    public void A_step_id_that_matches_no_step_counts_as_finished()
    {
        PlanRunEvent[] events = [Event(null, RunEventKind.RunStarted), .. Filler(9, FleetPlanStore.MaxEvents)];

        List<PlanRunEvent> kept = Trim([Step(1, StepStatus.Pending)], events);

        Assert.Equal(FleetPlanStore.MaxEvents, kept.Count);
        Assert.Equal(RunEventKind.RunStarted, kept[0].Kind);
    }

    [Fact]
    public void The_kept_events_keep_their_original_order()
    {
        PlanRunEvent[] events = [Event(null, RunEventKind.RunStarted), .. Filler(1, 150), .. Filler(2, 300), .. Filler(1, 100, "late")];

        List<PlanRunEvent> kept = Trim([Step(1, StepStatus.Running), Step(2, StepStatus.Done)], events);

        int[] positions = kept.Select(runEvent => Array.IndexOf(events, runEvent)).ToArray();
        Assert.Equal(positions.OrderBy(position => position), positions);
        Assert.Equal(FleetPlanStore.MaxEvents, kept.Count);
    }
}
