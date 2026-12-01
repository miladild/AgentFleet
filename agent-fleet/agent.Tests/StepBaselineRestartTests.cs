using System.Text;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

// A step's starting state is kept beside the plan, so a restart or a re-approval does not take a new one. A "restart" here is a
// second runner over the same store: the first run is cut by cancelling its token from inside the model call, the way a clean
// shutdown cuts it, and the step stays running with its starting state on disk.
public sealed partial class PlanRunnerTests
{
    private const string BaselineTakenEvent = "step-baseline-taken";
    private const string BaselineRetakenEvent = "step-baseline-retaken";
    private const string BaselineUnsavedEvent = "step-baseline-unsaved";
    private const string UnlistedFilesEvent = "unlisted-files";

    private static string FingerprintForTest(PlanStep step) => StepBaselines.FingerprintOf(step);

    private string BaselineFolder(string planId, int stepId) => Path.Combine(PlansDirectory, "step-baselines", planId, stepId.ToString());

    private PlanRunner GitRunner(IStepAgent agent, Func<string, string>? verify = null) =>
        new PlanRunnerBuilder(Store)
            .WithTools(new PlanTools(Store, Valid, (command, directory, cancellationToken) => command.StartsWith("git ", StringComparison.Ordinal)
                ? FailFirstTests.RunShell(command, directory, cancellationToken)
                : Task.FromResult((verify ?? Pass)(command))))
            .WithAgent(agent)
            .WithTransientDelay(_ => TimeSpan.Zero)
            .WithDelayAsync((_, _) => Task.CompletedTask)
            .Build();

    // An approved plan whose project folder is the given one.
    private PlanRecord ApprovedInProject(string project, params PlanStepInput[] steps)
    {
        PlanRecord plan = Store.Update(NewPlan(steps).Id, current => current with { WorkingDirectory = project })!;
        return Store.Approve(plan.Id, autoRetries: 0)!;
    }

    private static IReadOnlyList<PlanRunEvent> EventsOf(FleetPlanStore store, string planId, string kind) =>
        (store.Get(planId)?.Events ?? []).Where(runEvent => runEvent.Kind == kind).ToArray();

    [Fact]
    public async Task A_required_file_still_missing_after_a_restart_refuses_the_step()
    {
        string project = NewGitProject();
        try
        {
            PlanRecord plan = ApprovedInProject(project,
                new PlanStepInput("add the module", "detail", ["src/limit.cs", "src/new.ts"], "dotnet build", "standard", RetrySafe: true));
            using var cut = new CancellationTokenSource();
            int round = 0;
            var agent = new FakeStepAgent((_, _, _) =>
            {
                round++;
                if (round == 1)
                {
                    File.WriteAllText(Path.Combine(project, "src", "new.ts"), "export {};\n");
                    cut.Cancel();
                    return Task.FromResult("Created the module.");
                }

                File.Delete(Path.Combine(project, "src", "new.ts"));
                return Task.FromResult("Removed the module.");
            });
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => GitRunner(agent).RunPlanAsync(plan.Id, cut.Token));
            Assert.Equal(StepStatus.Running, Store.Get(plan.Id)!.Steps[0].Status);

            await GitRunner(agent).RunPlanAsync(plan.Id, default);

            PlanRecord after = Store.Get(plan.Id)!;
            Assert.NotEqual(StepStatus.Done, after.Steps[0].Status);
            Assert.NotEqual(PlanStatus.Done, after.Status);
        }
        finally
        {
            ScratchPaths.DeleteTree(project);
        }
    }

    [Fact]
    public async Task A_stray_file_left_before_a_restart_is_named_in_the_extra_round()
    {
        string project = NewGitProject();
        try
        {
            PlanRecord plan = ApprovedInProject(project,
                new PlanStepInput("edit the limit", "detail", ["src/limit.cs"], "dotnet build", "standard", RetrySafe: true));
            using var cut = new CancellationTokenSource();
            int round = 0;
            var agent = new FakeStepAgent((_, _, _) =>
            {
                round++;
                if (round == 1)
                {
                    File.WriteAllText(Path.Combine(project, "scratch.js"), "try it\n");
                    cut.Cancel();
                    return Task.FromResult("Started the change.");
                }

                File.WriteAllText(Path.Combine(project, "src", "limit.cs"), "new code\n");
                return Task.FromResult("Changed the limit.");
            });
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => GitRunner(agent).RunPlanAsync(plan.Id, cut.Token));

            await GitRunner(agent).RunPlanAsync(plan.Id, default);

            PlanRunEvent unlisted = Assert.Single(EventsOf(Store, plan.Id, UnlistedFilesEvent));
            Assert.Contains("scratch.js", unlisted.Detail, StringComparison.Ordinal);
        }
        finally
        {
            ScratchPaths.DeleteTree(project);
        }
    }

    [Fact]
    public async Task Fail_first_after_a_restart_compares_the_new_tests_with_the_code_from_before_the_step()
    {
        string project = NewGitProject();
        try
        {
            var setup = WorkerPlan(project, CodeAndTestsStep() with { RetrySafe = true });
            var workspaces = new FakeWorkerWorkspaceManager(new WorkerWorkspaceRecoveryAnalysis([], [], []))
            {
                ScratchBehaviour = call => Task.FromResult(OldCodeInOverlay(call)
                    ? new FailFirstCheckResult(1, "Exit code: 1", 0.1)
                    : new FailFirstCheckResult(0, "Exit code: 0", 0.1))
            };
            using var cut = new CancellationTokenSource();
            int round = 0;
            var agent = new FakeStepAgent((_, _, _) =>
            {
                round++;
                if (round == 1)
                {
                    File.WriteAllText(Path.Combine(project, "src", "limit.cs"), "new code\n");
                    cut.Cancel();
                    return Task.FromResult("Wrote the code.");
                }

                Directory.CreateDirectory(Path.Combine(project, "tests"));
                File.WriteAllText(Path.Combine(project, "tests", "LimitTests.cs"), "tests\n");
                return Task.FromResult("Wrote the tests.");
            });
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                WorkerRunner(agent, workspaces, setup.Options, setup.Health, FailFirstMode.Enforce).RunPlanAsync(setup.Plan.Id, cut.Token));

            await WorkerRunner(agent, workspaces, setup.Options, setup.Health, FailFirstMode.Enforce).RunPlanAsync(setup.Plan.Id, default);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.Equal(PlanStatus.Done, after.Status);
            Assert.Equal("failed-before", OutcomeOf(Assert.Single(FailFirstEvents(after))));
        }
        finally
        {
            ScratchPaths.DeleteTree(project);
        }
    }

    // The scratch check is given the project as the step started, with the code from before the step in the overlay.
    private static bool OldCodeInOverlay(FakeScratchCall call) =>
        call.Overlay.TryGetValue("src/limit.cs", out byte[]? code) && code is not null && Encoding.UTF8.GetString(code) == "old code\n";

    [Fact]
    public async Task Fail_first_after_a_re_approval_in_the_same_runner_compares_with_the_code_from_before_the_step()
    {
        string project = NewGitProject();
        try
        {
            var setup = WorkerPlan(project, CodeAndTestsStep() with { RetrySafe = true });
            var workspaces = new FakeWorkerWorkspaceManager(new WorkerWorkspaceRecoveryAnalysis([], [], []))
            {
                ScratchBehaviour = call => Task.FromResult(OldCodeInOverlay(call)
                    ? new FailFirstCheckResult(1, "Exit code: 1", 0.1)
                    : new FailFirstCheckResult(0, "Exit code: 0", 0.1))
            };
            PlanRunner? runner = null;
            int round = 0;
            var agent = new FakeStepAgent((_, _, _) =>
            {
                round++;
                if (round == 1)
                {
                    File.WriteAllText(Path.Combine(project, "src", "limit.cs"), "new code\n");
                    runner!.Stop(setup.Plan.Id);
                    return Task.FromResult("Wrote the code.");
                }

                Directory.CreateDirectory(Path.Combine(project, "tests"));
                File.WriteAllText(Path.Combine(project, "tests", "LimitTests.cs"), "tests\n");
                return Task.FromResult("Wrote the tests.");
            });
            runner = WorkerRunner(agent, workspaces, setup.Options, setup.Health, FailFirstMode.Enforce);
            await runner.RunPlanAsync(setup.Plan.Id, default);
            Assert.Equal(PlanStatus.Blocked, Store.Get(setup.Plan.Id)!.Status);

            Store.Approve(setup.Plan.Id, autoRetries: 0);
            await runner.RunPlanAsync(setup.Plan.Id, default);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.Equal(PlanStatus.Done, after.Status);
            Assert.Equal("failed-before", OutcomeOf(Assert.Single(FailFirstEvents(after))));
        }
        finally
        {
            ScratchPaths.DeleteTree(project);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_step_finished_after_a_restart_has_the_same_done_note_as_one_finished_without_it(bool restart)
    {
        string reference = await FinishedDoneNoteAsync(restart: false);
        string actual = await FinishedDoneNoteAsync(restart);

        Assert.Contains("helper.js", reference, StringComparison.Ordinal);
        Assert.Equal(reference, actual);
    }

    // Runs one step to done with the same script, cut after its first round when asked, and returns the step-done note.
    private async Task<string> FinishedDoneNoteAsync(bool restart)
    {
        string project = NewGitProject();
        try
        {
            PlanRecord plan = ApprovedInProject(project,
                new PlanStepInput("edit the limit", "detail", ["src/limit.cs"], "dotnet build", "standard", RetrySafe: true));
            using var cut = new CancellationTokenSource();
            int round = 0;
            var agent = new FakeStepAgent((_, _, _) =>
            {
                round++;
                File.WriteAllText(Path.Combine(project, "src", "limit.cs"), "new code\n");
                if (round == 1)
                {
                    // A file no step names: the done note reports it, with a restart in between or without one.
                    File.WriteAllText(Path.Combine(project, "helper.js"), "helper\n");
                    if (restart)
                    {
                        cut.Cancel();
                    }
                }

                return Task.FromResult("Changed the limit.");
            });
            if (restart)
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => GitRunner(agent).RunPlanAsync(plan.Id, cut.Token));
            }

            await GitRunner(agent).RunPlanAsync(plan.Id, default);

            PlanRecord after = Store.Get(plan.Id)!;
            Assert.Equal(PlanStatus.Done, after.Status);
            return Assert.Single(EventsOf(Store, plan.Id, RunEventKind.StepDone)).Detail;
        }
        finally
        {
            ScratchPaths.DeleteTree(project);
        }
    }

    [Fact]
    public async Task Worker_edits_recovered_after_a_restart_are_checked_against_the_stored_starting_state()
    {
        string project = NewFolderProject();
        File.WriteAllText(Path.Combine(project, "a.cs"), "baseline");
        try
        {
            PlanRecord plan = Store.Update(NewPlan(new PlanStepInput("recover worker work", "detail", ["a.cs", "new.cs"], "dotnet build", "standard",
                RetrySafe: true)).Id, current => current with { WorkingDirectory = project })!;
            plan = Store.SelectMachine(plan.Id, 1, "worker-a", out string? selectionError)!;
            Assert.Null(selectionError);
            plan = Store.Approve(plan.Id, autoRetries: 0)!;
            Store.Update(plan.Id, current => current with
            {
                Status = PlanStatus.Running,
                Steps = current.Steps.Select(step => step with { Status = StepStatus.Running, Attempts = 1 }).ToList()
            });
            Store.SaveWorkerBaseline(plan.Id, 1, 1, "worker-a", new Dictionary<string, string> { ["a.cs"] = "baseline" });
            Store.AddEvent(plan.Id,
                RunEvents.ForStep(1, 1, "standard", RunEventKind.AttemptStarted, "Interrupted attempt.")
                    with { Node = "worker-a", ModelNode = "worker-a", WorkspaceNode = "worker-a" });
            Store.AddEvent(plan.Id,
                RunEvents.ForStep(1, 1, "standard", RunEventKind.WorkspaceStaged, "Staged the project.")
                    with { Node = "worker-a", ModelNode = "worker-a", WorkspaceNode = "worker-a" });

            PlanStep step = Store.Get(plan.Id)!.Steps[0];
            var starting = new StepBaseline(FingerprintForTest(step), DateTimeOffset.UtcNow,
                new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.Combine(project, "a.cs") },
                new Dictionary<string, string>(),
                [Path.Combine(project, "new.cs")],
                null);
            Assert.True(new StepBaselineStore(PlansDirectory, NullLogger.Instance).Save(plan.Id, 1, project, starting));

            var workspaces = new FakeWorkerWorkspaceManager(new WorkerWorkspaceRecoveryAnalysis(["a.cs"], ["a.cs"], []));
            FakeStepAgent agent = Agent();

            await Runner(agent, Pass, workerWorkspaces: workspaces).RunPlanAsync(plan.Id, default);

            PlanRecord after = Store.Get(plan.Id)!;
            Assert.NotEqual(StepStatus.Done, after.Steps[0].Status);
            Assert.NotEqual(PlanStatus.Done, after.Status);
        }
        finally
        {
            ScratchPaths.DeleteTree(project);
        }
    }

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

    // A step that writes helper.js in its first round and changes src/limit.cs in every round, so its work is visible to the checks.
    // The checks fail until the test sets passing; the step then parks (autoRetries is 0).
    private static FakeStepAgent HelperWriter(string project)
    {
        int calls = 0;
        return new FakeStepAgent((_, _, _) =>
        {
            calls++;
            if (calls == 1)
            {
                File.WriteAllText(Path.Combine(project, "helper.js"), "helper\n");
            }

            File.WriteAllText(Path.Combine(project, "src", "limit.cs"), $"code {calls}\n");
            return Task.FromResult("Changed the limit.");
        });
    }

    private static string[] DetailsOf(FleetPlanStore store, string planId, string kind) =>
        EventsOf(store, planId, kind).Select(runEvent => runEvent.Detail).ToArray();

    // The step is retried after the user's changes: the test's checks pass from now on.
    private async Task RetryAfterParkAsync(PlanRunner runner, PlanRecord plan)
    {
        Store.RetryStep(plan.Id, 1);
        if (Store.Get(plan.Id)!.Status == PlanStatus.Blocked)
        {
            Store.Approve(plan.Id, autoRetries: 0);
        }

        await runner.RunPlanAsync(plan.Id, default);
    }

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
            Assert.All(DetailsOf(Store, plan.Id, UnlistedFilesEvent), detail => Assert.DoesNotContain("notes.md", detail, StringComparison.Ordinal));
            Assert.All(DetailsOf(Store, plan.Id, RunEventKind.StepDone), detail => Assert.DoesNotContain("notes.md", detail, StringComparison.Ordinal));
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
                Assert.All(DetailsOf(Store, plan.Id, UnlistedFilesEvent), detail => Assert.DoesNotContain("notes.md", detail, StringComparison.Ordinal));
                Assert.All(DetailsOf(Store, plan.Id, RunEventKind.StepDone), detail => Assert.DoesNotContain("notes.md", detail, StringComparison.Ordinal));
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
            Assert.All(DetailsOf(Store, plan.Id, UnlistedFilesEvent), detail => Assert.DoesNotContain("notes.md", detail, StringComparison.Ordinal));
            Assert.All(DetailsOf(Store, plan.Id, RunEventKind.StepDone), detail => Assert.DoesNotContain("notes.md", detail, StringComparison.Ordinal));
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
        var health = new FleetHealthMonitor(options, new HealthyNodeFactory());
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

            Runner(Agent(), Pass).SkipStep(plan.Id, 1);

            Assert.Equal(StepStatus.Done, Store.Get(plan.Id)!.Steps[0].Status);
            Assert.False(Directory.Exists(BaselineFolder(plan.Id, 1)));
        }
        finally
        {
            ScratchPaths.DeleteTree(project);
        }
    }
}
