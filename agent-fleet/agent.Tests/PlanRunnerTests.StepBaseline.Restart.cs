using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

public sealed partial class PlanRunnerTests
{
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
            FakeStepAgent agent = FakeStepAgent.Replying();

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
}
