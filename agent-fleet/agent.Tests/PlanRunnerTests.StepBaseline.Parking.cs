namespace AgentFleet.Tests;

public sealed partial class PlanRunnerTests
{
    [Fact]
    public async Task A_file_the_user_adds_while_the_step_is_parked_is_not_charged_to_it()
    {
        string project = NewGitProject();
        try
        {
            bool checksPass = false;
            PlanRunner runner = GitRunner(HelperWriter(project), command => checksPass ? Pass(command) : Fail(command));
            PlanRecord plan = ApprovedInProject(project, CodeOnlyStep());
            await runner.RunPlanAsync(plan.Id, default);
            Assert.Equal(StepStatus.Parked, Store.Get(plan.Id)!.Steps[0].Status);

            File.WriteAllText(Path.Combine(project, "notes.md"), "the user's notes\n");
            checksPass = true;
            await RetryAfterParkAsync(runner, plan);

            Assert.Equal(PlanStatus.Done, Store.Get(plan.Id)!.Status);
            Assert.Single(EventsOf(Store, plan.Id, BaselineRetakenEvent));
            AssertUserNotesNotCharged(plan.Id);
        }
        finally
        {
            ScratchPaths.DeleteTree(project);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_parked_step_with_no_edit_while_parked_keeps_the_file_it_created_charged_to_it(bool restart)
    {
        string project = NewGitProject();
        try
        {
            bool checksPass = false;
            FakeStepAgent agent = HelperWriter(project);
            PlanRunner runner = GitRunner(agent, command => checksPass ? Pass(command) : Fail(command));
            PlanRecord plan = ApprovedInProject(project, CodeOnlyStep());
            await runner.RunPlanAsync(plan.Id, default);
            Assert.Equal(StepStatus.Parked, Store.Get(plan.Id)!.Steps[0].Status);

            checksPass = true;
            if (restart)
            {
                runner = GitRunner(agent, command => checksPass ? Pass(command) : Fail(command));
            }

            await RetryAfterParkAsync(runner, plan);

            Assert.Empty(EventsOf(Store, plan.Id, BaselineRetakenEvent));
            PlanRunEvent unlisted = Assert.Single(EventsOf(Store, plan.Id, UnlistedFilesEvent));
            Assert.Contains("helper.js", unlisted.Detail, StringComparison.Ordinal);
        }
        finally
        {
            ScratchPaths.DeleteTree(project);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_file_the_user_adds_during_a_clean_shutdown_is_not_charged_after_the_restart(bool userAddsFile)
    {
        string project = NewGitProject();
        try
        {
            PlanRecord plan = ApprovedInProject(project, CodeOnlyStep() with { RetrySafe = true });
            using var cut = new CancellationTokenSource();
            int round = 0;
            var agent = new FakeStepAgent((_, _, _) =>
            {
                round++;
                File.WriteAllText(Path.Combine(project, "src", "limit.cs"), $"code {round}\n");
                if (round == 1)
                {
                    File.WriteAllText(Path.Combine(project, "scratch.js"), "try it\n");
                    cut.Cancel();
                }

                return Task.FromResult("Changed the limit.");
            });
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => GitRunner(agent).RunPlanAsync(plan.Id, cut.Token));
            if (userAddsFile)
            {
                File.WriteAllText(Path.Combine(project, "notes.md"), "added while the runner was down\n");
            }

            await GitRunner(agent).RunPlanAsync(plan.Id, default);

            Assert.Equal(PlanStatus.Done, Store.Get(plan.Id)!.Status);
            if (userAddsFile)
            {
                Assert.Single(EventsOf(Store, plan.Id, BaselineRetakenEvent));
                AssertUserNotesNotCharged(plan.Id);
            }
            else
            {
                Assert.Empty(EventsOf(Store, plan.Id, BaselineRetakenEvent));
                Assert.Contains("scratch.js", Assert.Single(DetailsOf(Store, plan.Id, UnlistedFilesEvent)), StringComparison.Ordinal);
            }
        }
        finally
        {
            ScratchPaths.DeleteTree(project);
        }
    }

    [Fact]
    public async Task A_file_the_step_must_create_is_still_required_after_its_starting_state_is_taken_again()
    {
        string project = NewGitProject();
        try
        {
            PlanRecord plan = ApprovedInProject(project,
                new PlanStepInput("add the module", "detail", ["src/limit.cs", "src/new.ts"], "dotnet build", "standard", RetrySafe: true));
            bool checksPass = false;
            int calls = 0;
            var agent = new FakeStepAgent((_, _, _) =>
            {
                calls++;
                File.WriteAllText(Path.Combine(project, "src", "limit.cs"), $"code {calls}\n");
                string module = Path.Combine(project, "src", "new.ts");
                if (checksPass)
                {
                    File.Delete(module);
                }
                else
                {
                    File.WriteAllText(module, "export {};\n");
                }

                return Task.FromResult("Worked on the module.");
            });
            PlanRunner runner = GitRunner(agent, command => checksPass ? Pass(command) : Fail(command));
            await runner.RunPlanAsync(plan.Id, default);
            Assert.Equal(StepStatus.Parked, Store.Get(plan.Id)!.Steps[0].Status);

            File.WriteAllText(Path.Combine(project, "notes.md"), "the user's notes\n");
            checksPass = true;
            await RetryAfterParkAsync(runner, plan);

            Assert.Single(EventsOf(Store, plan.Id, BaselineRetakenEvent));
            Assert.NotEqual(StepStatus.Done, Store.Get(plan.Id)!.Steps[0].Status);
            Assert.NotEqual(PlanStatus.Done, Store.Get(plan.Id)!.Status);
        }
        finally
        {
            ScratchPaths.DeleteTree(project);
        }
    }

    [Fact]
    public async Task A_step_blocked_after_a_restart_does_not_charge_a_file_the_user_added_while_the_runner_was_down()
    {
        string project = NewGitProject();
        try
        {
            PlanRecord plan = ApprovedInProject(project,
                new PlanStepInput("edit the limit", "detail", ["src/limit.cs"], "dotnet build", "standard", RetrySafe: false));
            using var cut = new CancellationTokenSource();
            int round = 0;
            var agent = new FakeStepAgent((_, _, _) =>
            {
                round++;
                File.WriteAllText(Path.Combine(project, "src", "limit.cs"), $"code {round}\n");
                if (round == 1)
                {
                    cut.Cancel();
                }

                return Task.FromResult("Changed the limit.");
            });
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => GitRunner(agent).RunPlanAsync(plan.Id, cut.Token));
            File.WriteAllText(Path.Combine(project, "notes.md"), "added while the runner was down\n");

            await GitRunner(agent).RunPlanAsync(plan.Id, default);
            Assert.Equal(PlanStatus.Blocked, Store.Get(plan.Id)!.Status);

            await RetryAfterParkAsync(GitRunner(agent), plan);

            PlanRecord after = Store.Get(plan.Id)!;
            Assert.Equal(PlanStatus.Done, after.Status);
            AssertUserNotesNotCharged(plan.Id);
        }
        finally
        {
            ScratchPaths.DeleteTree(project);
        }
    }

    [Fact]
    public async Task A_parallel_step_that_parks_leaves_a_stop_mark()
    {
        FleetNodeConfig hub = new("hub", "http://hub.example.test/v1", "m", "hub", "heavy", Fallback: true);
        FleetOptions options = OptionsWithNodes(hub,
            new FleetNodeConfig("worker-a", "http://worker-a.example.test/v1", "m", "worker", "standard"),
            new FleetNodeConfig("worker-b", "http://worker-b.example.test/v1", "m", "worker", "light"));
        var health = new FleetHealthMonitor(options, TestHttpClientFactory.Healthy());
        PlanRecord plan = Store.Approve(Store.Create(new PlanDraft("Group", "Two at once", ProjectDirectory, ["a"], ["q?"], ["r"], null, null,
        [
            new PlanStepInput("write the first file", "detail", ["one.txt"], "check one", "standard", ParallelGroup: "pair"),
            new PlanStepInput("write the second file", "detail", ["two.txt"], "check two", "light", ParallelGroup: "pair"),
        ])).Id, recoveryScope: PlanRecoveryScope.WorkerOnly, autoRetries: 0)!;
        var agent = new FakeStepAgent((prompt, _, _) =>
        {
            string name = prompt.Contains("write the first file", StringComparison.Ordinal) ? "one.txt" : "two.txt";
            File.WriteAllText(Path.Combine(ProjectDirectory, name), "content " + Guid.NewGuid());
            return Task.FromResult("Wrote " + name);
        });
        PlanRunner runner = new PlanRunnerBuilder(Store)
            .WithTools(RepairTools(command => command == "check one" ? FailWith("one::exists") : Pass(command)))
            .WithAgent(agent)
            .WithFleetOptions(options)
            .WithHealthMonitor(health)
            .WithTransientDelay(_ => TimeSpan.Zero)
            .WithDelayAsync((_, _) => Task.CompletedTask)
            .Build();

        await runner.RunPlanAsync(plan.Id, default);

        Assert.Equal(StepStatus.Parked, Store.Get(plan.Id)!.Steps[0].Status);
        Assert.True(File.Exists(Path.Combine(BaselineFolder(plan.Id, 1), "stopped.json")));
    }
}
