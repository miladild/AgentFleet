namespace AgentFleet.Tests;

public sealed partial class PlanRunnerTests
{
    [Fact]
    public async Task A_finished_plan_has_no_starting_state_folder_left()
    {
        string project = NewGitProject();
        try
        {
            PlanRecord plan = ApprovedInProject(project, CodeOnlyStep());
            var agent = new FakeStepAgent((_, _, _) =>
            {
                File.WriteAllText(Path.Combine(project, "src", "limit.cs"), "new code\n");
                return Task.FromResult("Changed the limit.");
            });

            await GitRunner(agent).RunPlanAsync(plan.Id, default);

            Assert.Equal(PlanStatus.Done, Store.Get(plan.Id)!.Status);
            Assert.False(Directory.Exists(Path.Combine(PlansDirectory, "step-baselines", plan.Id)));
        }
        finally
        {
            ScratchPaths.DeleteTree(project);
        }
    }

    [Fact]
    public async Task A_finished_first_step_has_no_folder_while_the_second_step_runs()
    {
        string project = NewGitProject();
        try
        {
            PlanRecord plan = ApprovedInProject(project, CodeOnlyStep(), CodeOnlyStep() with { Title = "Change the limit again" });
            int calls = 0;
            bool firstGone = false;
            bool secondStarted = false;
            var agent = new FakeStepAgent((_, _, _) =>
            {
                calls++;
                if (calls == 2)
                {
                    firstGone = !Directory.Exists(BaselineFolder(plan.Id, 1));
                    secondStarted = Directory.Exists(BaselineFolder(plan.Id, 2));
                }

                File.WriteAllText(Path.Combine(project, "src", "limit.cs"), $"new code {calls}\n");
                return Task.FromResult("Changed the limit.");
            });

            await GitRunner(agent).RunPlanAsync(plan.Id, default);

            Assert.True(firstGone);
            Assert.True(secondStarted);
            Assert.Equal(PlanStatus.Done, Store.Get(plan.Id)!.Status);
        }
        finally
        {
            ScratchPaths.DeleteTree(project);
        }
    }

    [Fact]
    public void Starting_the_runner_removes_the_folders_of_finished_plans_and_steps_and_keeps_the_others()
    {
        string project = NewGitProject();
        try
        {
            PlanRecord done = Store.Update(NewPlan(CodeOnlyStep()).Id, current => current with { Status = PlanStatus.Done })!;
            PlanRecord rejected = Store.Update(NewPlan(CodeOnlyStep()).Id, current => current with { Status = PlanStatus.Rejected })!;
            string missing = Guid.NewGuid().ToString("N");
            PlanRecord partly = Store.Update(NewPlan(CodeOnlyStep(), CodeOnlyStep() with { Title = "Second" }).Id, current => current with
            {
                Status = PlanStatus.Blocked,
                Steps = current.Steps.Select(step => step.Id == 1 ? step with { Status = StepStatus.Done } : step).ToList()
            })!;
            PlanRecord waiting = NewPlan(CodeOnlyStep());
            foreach ((string planId, int stepId) in new[] { (done.Id, 1), (rejected.Id, 1), (missing, 1), (partly.Id, 1), (partly.Id, 2), (waiting.Id, 1) })
            {
                Directory.CreateDirectory(BaselineFolder(planId, stepId));
                File.WriteAllText(Path.Combine(BaselineFolder(planId, stepId), "baseline.json"), "{}");
            }

            using var stopping = new CancellationTokenSource();
            Runner(new FakeStepAgent((_, _, _) => Task.FromResult("unused")), Pass).Start(stopping.Token);
            stopping.Cancel();

            Assert.False(Directory.Exists(Path.Combine(PlansDirectory, "step-baselines", done.Id)));
            Assert.False(Directory.Exists(Path.Combine(PlansDirectory, "step-baselines", rejected.Id)));
            Assert.False(Directory.Exists(Path.Combine(PlansDirectory, "step-baselines", missing)));
            Assert.False(Directory.Exists(BaselineFolder(partly.Id, 1)));
            Assert.True(Directory.Exists(BaselineFolder(partly.Id, 2)));
            Assert.True(Directory.Exists(BaselineFolder(waiting.Id, 1)));
        }
        finally
        {
            ScratchPaths.DeleteTree(project);
        }
    }

    [Fact]
    public void Skipping_a_step_removes_its_starting_state_folder()
    {
        string project = NewGitProject();
        try
        {
            PlanRecord plan = Store.Update(NewPlan(CodeOnlyStep()).Id, current => current with
            {
                Status = PlanStatus.Blocked,
                WorkingDirectory = project,
                Steps = current.Steps.Select(step => step with { Status = StepStatus.Failed }).ToList()
            })!;
            Directory.CreateDirectory(BaselineFolder(plan.Id, 1));
            File.WriteAllText(Path.Combine(BaselineFolder(plan.Id, 1), "baseline.json"), "{}");

            Runner(FakeStepAgent.Replying(), Pass).SkipStep(plan.Id, 1);

            Assert.Equal(StepStatus.Done, Store.Get(plan.Id)!.Steps[0].Status);
            Assert.False(Directory.Exists(BaselineFolder(plan.Id, 1)));
        }
        finally
        {
            ScratchPaths.DeleteTree(project);
        }
    }
}
