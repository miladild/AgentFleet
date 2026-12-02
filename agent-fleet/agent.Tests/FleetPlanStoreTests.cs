namespace AgentFleet.Tests;

public sealed class FleetPlanStoreTests : PlanTestBase
{
    [Fact]
    public void Steps_are_numbered_from_one_with_defaults()
    {
        PlanRecord plan = NewPlan(Step("a", tier: "HEAVY"), Step("b", tier: "nonsense"), Step("c", verify: " "));

        Assert.Equal([1, 2, 3], plan.Steps.Select(step => step.Id));
        Assert.Equal(["heavy", "standard", "standard"], plan.Steps.Select(step => step.Tier));
        Assert.Null(plan.Steps[2].Verify);
        Assert.All(plan.Steps, step => Assert.Equal(StepStatus.Pending, step.Status));
        Assert.Equal(PlanStatus.AwaitingApproval, plan.Status);
    }

    [Fact]
    public void A_plan_needs_a_title_and_between_one_and_twenty_steps()
    {
        Assert.Throws<ArgumentException>(() => Store.Create(new PlanDraft("", "g", null, null, null, null, null, null, [Step("a")])));
        Assert.Throws<ArgumentException>(() => Store.Create(new PlanDraft("t", "g", null, null, null, null, null, null, [])));
        Assert.Throws<ArgumentException>(() => Store.Create(new PlanDraft("t", "g", null, null, null, null, null, null, Enumerable.Range(0, 21).Select(i => Step("s" + i)).ToList())));
        Assert.Throws<ArgumentException>(() => Store.Create(new PlanDraft("t", "g", null, null, null, null, null, null, [new PlanStepInput("", "d")])));
    }

    [Fact]
    public void A_saved_plan_round_trips_and_bad_ids_are_refused()
    {
        PlanRecord plan = NewPlan(Step("a"));

        PlanRecord? loaded = Store.Get(plan.Id);

        Assert.Equal(plan.Title, loaded!.Title);
        Assert.Equal(@"C:\work", loaded.WorkingDirectory);
        Assert.Null(Store.Get("../../secret"));
        Assert.Null(Store.Get("not-a-guid"));
        Assert.Null(Store.Get(new string('0', 32)));
    }

    [Fact]
    public void Only_a_waiting_or_blocked_plan_can_be_approved()
    {
        PlanRecord plan = NewPlan();

        Assert.Equal(PlanStatus.Approved, Store.Approve(plan.Id)!.Status);
        Assert.NotNull(Store.Get(plan.Id)!.ApprovedUtc);

        Store.Update(plan.Id, p => p with { Status = PlanStatus.Done });
        Assert.Equal(PlanStatus.Done, Store.Approve(plan.Id)!.Status);
    }

    [Fact]
    public void Reject_marks_the_plan_rejected_but_never_a_finished_one()
    {
        PlanRecord waiting = NewPlan();
        PlanRecord finished = NewPlan();
        Store.Update(finished.Id, p => p with { Status = PlanStatus.Done });

        Assert.Equal(PlanStatus.Rejected, Store.Reject(waiting.Id)!.Status);
        Assert.Equal(PlanStatus.Done, Store.Reject(finished.Id)!.Status);
    }

    [Fact]
    public void List_is_newest_first_and_counts_done_steps()
    {
        PlanRecord first = NewPlan(Step("a"), Step("b"));
        Thread.Sleep(15);
        PlanRecord second = NewPlan();
        Store.Update(first.Id, p => p with { Steps = p.Steps.Select(s => s.Id == 1 ? s with { Status = StepStatus.Done } : s).ToList() });

        IReadOnlyList<PlanSummary> list = Store.List();

        Assert.Equal(first.Id, list[0].Id);
        Assert.Equal(1, list[0].StepsDone);
        Assert.Equal(2, list[0].StepsTotal);
        Assert.Equal(second.Id, list[1].Id);
    }

    [Fact]
    public void FindActive_ignores_finished_and_rejected_plans()
    {
        PlanRecord done = NewPlan();
        Store.Update(done.Id, p => p with { Status = PlanStatus.Done });
        Thread.Sleep(15);
        PlanRecord waiting = NewPlan();

        Assert.Equal(waiting.Id, Store.FindActive()!.Id);
        Store.Reject(waiting.Id);
        Assert.Null(Store.FindActive());
    }

    [Fact]
    public void Markdown_carries_the_marker_status_boxes_and_a_fenced_diagram()
    {
        PlanRecord plan = Store.Create(new PlanDraft("T", "G", null, null, null, null, "flowchart TD\n  A-->B", null, [Step("a"), Step("b")]));
        plan = Store.Update(plan.Id, p => p with { Steps = p.Steps.Select(s => s.Id == 1 ? s with { Status = StepStatus.Done } : s).ToList() })!;

        string markdown = FleetPlanStore.ToMarkdown(plan);

        Assert.Contains($"[plan:{plan.Id}]", markdown);
        Assert.Contains("- [x] **1. a**", markdown);
        Assert.Contains("- [ ] **2. b**", markdown);
        Assert.Contains("```mermaid\nflowchart TD", markdown.Replace("\r\n", "\n"));
        Assert.Contains("Verify: `dotnet build`", markdown);
    }

    [Fact]
    public void The_marker_can_be_found_in_text_and_ids_are_validated()
    {
        string id = Guid.NewGuid().ToString("N");

        Assert.Equal(id, PlanMarker.FindMarkerId($"Plan saved. [plan:{id}]\nmore"));
        Assert.Null(PlanMarker.FindMarkerId("[plan:short]"));
        Assert.Null(PlanMarker.FindMarkerId(null));
        Assert.True(PlanId.IsValid(id));
        Assert.False(PlanId.IsValid("../x"));
    }
}
