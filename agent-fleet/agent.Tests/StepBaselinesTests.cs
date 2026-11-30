using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

// The memory cache in front of the step's starting state on disk: first write wins, memory and disk are forgotten separately,
// and a stored state that no longer fits the step is replaced with a reason.
public sealed class StepBaselinesTests : PlanTestBase
{
    // Inside the plans folder, which the base class removes when the test ends.
    private string Project => Path.Combine(PlansDirectory, "project");

    public StepBaselinesTests()
    {
        Directory.CreateDirectory(Path.Combine(Project, "src"));
    }

    private StepBaselines Baselines => new(new StepBaselineStore(PlansDirectory, NullLogger.Instance));

    private StepBaselineStore DiskStore => new(PlansDirectory, NullLogger.Instance);

    private PlanRecord PlanIn(string folder, params PlanStepInput[] steps)
    {
        PlanRecord plan = NewPlan(steps.Length > 0 ? steps : [Step("one")]);
        return Store.Update(plan.Id, current => current with { WorkingDirectory = folder })!;
    }

    private StepBaseline Taken(PlanStep step, string file, string head = "")
    {
        var untracked = new HashSet<string>();
        return new StepBaseline(StepBaselines.FingerprintOf(step), DateTimeOffset.UtcNow,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.GetFullPath(Path.Combine(Project, file)) },
            new Dictionary<string, string>(),
            [Path.GetFullPath(Path.Combine(Project, "src", "new.cs"))],
            head.Length == 0 ? null : new PlanTools.WorkSnapshot(head, new Dictionary<string, byte[]>(), untracked, new HashSet<string>(), new HashSet<string>()));
    }

    [Fact]
    public void The_first_state_recorded_for_a_step_is_kept_and_a_later_one_is_not_taken()
    {
        PlanRecord plan = PlanIn(Project);
        PlanStep step = plan.Steps[0];
        StepBaselines baselines = Baselines;
        bool secondTaken = false;

        baselines.Ensure(plan, step, () => Taken(step, "src/first.cs", "head-1"));
        BaselineRecording? second = baselines.Ensure(plan, step, () =>
        {
            secondTaken = true;
            return Taken(step, "src/second.cs", "head-2");
        });

        Assert.Null(second);
        Assert.False(secondTaken);
        Assert.Equal("head-1", baselines.WorkSnapshotAt(plan, step)!.Head);
        Assert.Equal([Path.GetFullPath(Path.Combine(Project, "src", "first.cs"))], baselines.FilesAtStart(plan, step)!.ToArray());
    }

    [Fact]
    public void A_state_is_kept_apart_by_plan_and_by_step()
    {
        PlanRecord first = PlanIn(Project, Step("one"), Step("two"));
        PlanRecord second = PlanIn(Project, Step("other"));
        StepBaselines baselines = Baselines;

        baselines.Ensure(first, first.Steps[0], () => Taken(first.Steps[0], "src/a.cs", "head-1"));
        baselines.Ensure(first, first.Steps[1], () => Taken(first.Steps[1], "src/b.cs", "head-2"));
        baselines.Ensure(second, second.Steps[0], () => Taken(second.Steps[0], "src/c.cs", "head-3"));

        Assert.Equal("head-1", baselines.WorkSnapshotAt(first, first.Steps[0])!.Head);
        Assert.Equal("head-2", baselines.WorkSnapshotAt(first, first.Steps[1])!.Head);
        Assert.Equal("head-3", baselines.WorkSnapshotAt(second, second.Steps[0])!.Head);
    }

    [Fact]
    public void Forget_removes_the_state_from_memory_and_from_disk()
    {
        PlanRecord plan = PlanIn(Project);
        PlanStep step = plan.Steps[0];
        StepBaselines baselines = Baselines;
        baselines.Ensure(plan, step, () => Taken(step, "src/a.cs"));
        Assert.True(DiskStore.HasBaseline(plan.Id, 1));

        baselines.Forget(plan.Id, 1);

        Assert.Null(baselines.Get(plan, step));
        Assert.False(DiskStore.HasBaseline(plan.Id, 1));
    }

    [Fact]
    public void A_plan_without_a_project_folder_keeps_its_state_in_memory_only()
    {
        PlanRecord plan = PlanIn(Path.Combine(Project, "missing"));
        PlanStep step = plan.Steps[0];
        StepBaselines baselines = Baselines;

        BaselineRecording? recording = baselines.Ensure(plan, step, () => Taken(step, "src/a.cs", "head-1"));

        Assert.Null(recording);
        Assert.Equal("head-1", baselines.WorkSnapshotAt(plan, step)!.Head);
        Assert.False(DiskStore.HasBaseline(plan.Id, 1));
    }

    [Fact]
    public void After_ForgetPlanMemory_the_state_is_read_back_from_disk()
    {
        PlanRecord plan = PlanIn(Project);
        PlanStep step = plan.Steps[0];
        StepBaselines baselines = Baselines;
        baselines.Ensure(plan, step, () => Taken(step, "src/a.cs", "head-1"));

        baselines.ForgetPlanMemory(plan.Id);

        Assert.Equal("head-1", baselines.WorkSnapshotAt(plan, step)!.Head);
        Assert.Equal([Path.GetFullPath(Path.Combine(Project, "src", "a.cs"))], baselines.FilesAtStart(plan, step)!.ToArray());
    }

    [Fact]
    public void A_changed_list_of_step_files_drops_the_state_and_records_it_again_with_a_reason()
    {
        PlanRecord plan = PlanIn(Project, Step("one"));
        PlanStep step = plan.Steps[0];
        StepBaselines baselines = Baselines;
        baselines.Ensure(plan, step, () => Taken(step, "src/a.cs", "head-1"));

        PlanStep changed = step with { Files = ["src/changed.cs"] };
        PlanRecord changedPlan = Store.Update(plan.Id, current => current with { Steps = [changed] })!;

        Assert.Null(baselines.Get(changedPlan, changed));
        BaselineRecording? recording = baselines.Ensure(changedPlan, changed, () => Taken(changed, "src/changed.cs", "head-2"));

        Assert.NotNull(recording);
        Assert.NotNull(recording.RetakenReason);
        Assert.True(recording.Saved);
        Assert.Equal("head-2", baselines.WorkSnapshotAt(changedPlan, changed)!.Head);
    }

    [Fact]
    public void ForgetPlanMemory_keeps_a_state_that_could_not_be_saved()
    {
        PlanRecord plan = PlanIn(Path.Combine(Project, "missing"));
        PlanStep step = plan.Steps[0];
        StepBaselines baselines = Baselines;
        baselines.Ensure(plan, step, () => Taken(step, "src/a.cs", "head-1"));

        baselines.ForgetPlanMemory(plan.Id);

        Assert.Equal("head-1", baselines.WorkSnapshotAt(plan, step)!.Head);
    }

    [Fact]
    public void The_factory_is_not_called_when_a_state_already_exists()
    {
        PlanRecord plan = PlanIn(Project);
        PlanStep step = plan.Steps[0];
        StepBaselines baselines = Baselines;
        baselines.Ensure(plan, step, () => Taken(step, "src/a.cs"));

        BaselineRecording? recording = baselines.Ensure(plan, step, () => throw new InvalidOperationException("must not be called"));

        Assert.Null(recording);
    }

    [Fact]
    public void Sweep_keeps_the_folder_of_a_plan_that_cannot_be_read()
    {
        PlanRecord plan = PlanIn(Project);
        PlanStep step = plan.Steps[0];
        StepBaselines baselines = Baselines;
        baselines.Ensure(plan, step, () => Taken(step, "src/a.cs"));

        baselines.Sweep(_ => throw new IOException("unreadable"));

        Assert.True(DiskStore.HasBaseline(plan.Id, 1));
    }

    [Fact]
    public void Sweep_removes_the_folders_of_done_steps_and_keeps_open_ones()
    {
        PlanRecord plan = PlanIn(Project, Step("one"), Step("two"));
        StepBaselines baselines = Baselines;
        baselines.Ensure(plan, plan.Steps[0], () => Taken(plan.Steps[0], "src/a.cs"));
        baselines.Ensure(plan, plan.Steps[1], () => Taken(plan.Steps[1], "src/b.cs"));
        PlanRecord current = Store.Update(plan.Id, latest => latest with
        {
            Steps = latest.Steps.Select(step => step.Id == 1 ? step with { Status = StepStatus.Done } : step).ToList()
        })!;

        baselines.Sweep(Store.Get);

        Assert.False(DiskStore.HasBaseline(current.Id, 1));
        Assert.True(DiskStore.HasBaseline(current.Id, 2));
    }
}
