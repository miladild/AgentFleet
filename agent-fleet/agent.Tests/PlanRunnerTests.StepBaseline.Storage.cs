using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

public sealed partial class PlanRunnerTests
{
    [Fact]
    public async Task An_old_plan_without_a_starting_state_folder_runs_normally_and_records_each_step_once()
    {
        string project = NewGitProject();
        try
        {
            PlanRecord plan = ApprovedInProject(project, CodeOnlyStep(), CodeOnlyStep() with { Title = "Change the limit again" });
            var agent = new FakeStepAgent((_, _, _) =>
            {
                File.WriteAllText(Path.Combine(project, "src", "limit.cs"), "new code\n");
                return Task.FromResult("Changed the limit.");
            });

            await GitRunner(agent).RunPlanAsync(plan.Id, default);

            PlanRecord after = Store.Get(plan.Id)!;
            Assert.Equal(PlanStatus.Done, after.Status);
            Assert.Equal(2, EventsOf(Store, plan.Id, BaselineTakenEvent).Count);
            Assert.Empty(EventsOf(Store, plan.Id, BaselineRetakenEvent));
        }
        finally
        {
            ScratchPaths.DeleteTree(project);
        }
    }

    [Fact]
    public async Task A_damaged_stored_starting_state_is_recorded_again_with_its_reason()
    {
        string project = NewGitProject();
        try
        {
            PlanRecord plan = ApprovedInProject(project, CodeOnlyStep());
            Directory.CreateDirectory(BaselineFolder(plan.Id, 1));
            File.WriteAllText(Path.Combine(BaselineFolder(plan.Id, 1), "baseline.json"), "{ not json");
            bool readableDuringRun = false;
            var agent = new FakeStepAgent((_, _, _) =>
            {
                readableDuringRun = new StepBaselineStore(PlansDirectory, NullLogger.Instance)
                    .Load(plan.Id, 1, project, FingerprintForTest(Store.Get(plan.Id)!.Steps[0]), out _) is not null;
                File.WriteAllText(Path.Combine(project, "src", "limit.cs"), "new code\n");
                return Task.FromResult("Changed the limit.");
            });

            await GitRunner(agent).RunPlanAsync(plan.Id, default);

            PlanRunEvent retaken = Assert.Single(EventsOf(Store, plan.Id, BaselineRetakenEvent));
            Assert.Contains("could not be read", retaken.Detail, StringComparison.Ordinal);
            Assert.True(readableDuringRun);
            Assert.Equal(PlanStatus.Done, Store.Get(plan.Id)!.Status);
        }
        finally
        {
            ScratchPaths.DeleteTree(project);
        }
    }

    [Fact]
    public async Task A_starting_state_that_cannot_be_saved_still_lets_the_step_complete_and_says_so()
    {
        string project = NewGitProject();
        try
        {
            PlanRecord plan = ApprovedInProject(project, CodeOnlyStep());
            // A file where the plan's folder should be: nothing can be created under it.
            Directory.CreateDirectory(Path.Combine(PlansDirectory, "step-baselines"));
            File.WriteAllText(Path.Combine(PlansDirectory, "step-baselines", plan.Id), "not a folder");
            var agent = new FakeStepAgent((_, _, _) =>
            {
                File.WriteAllText(Path.Combine(project, "src", "limit.cs"), "new code\n");
                return Task.FromResult("Changed the limit.");
            });

            await GitRunner(agent).RunPlanAsync(plan.Id, default);

            Assert.Equal(PlanStatus.Done, Store.Get(plan.Id)!.Status);
            Assert.Single(EventsOf(Store, plan.Id, BaselineUnsavedEvent));
        }
        finally
        {
            ScratchPaths.DeleteTree(project);
        }
    }
}
