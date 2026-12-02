using Microsoft.Data.Sqlite;
using static AgentFleet.Tests.TestDoubles;

namespace AgentFleet.Tests;

public sealed partial class PlanContextTests : ContextTestBase
{
    [Fact]
    public async Task After_a_backend_restart_the_plan_resumes_in_the_same_context_with_the_handoff_intact()
    {
        // Step two only writes one file, so it is marked safe to replay: without that mark an interrupted step waits for
        // the user (see the test below).
        PlanRecord plan = Approved(Plans, Step("Step one", "a.txt"), Step("Step two", "b.txt", retrySafe: true));
        using var shutdown = new CancellationTokenSource();
        var firstRun = new FakeStepAgent((prompt, _, _) =>
        {
            if (prompt.Contains("(1 of 2)"))
            {
                File.WriteAllText(File1, "one");
                Journal.RecordDecision("Keep everything in one module", null);
                return Task.FromResult("ok");
            }

            shutdown.Cancel();
            throw new OperationCanceledException(shutdown.Token);
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Runner(firstRun).RunPlanAsync(plan.Id, shutdown.Token));
        string contextId = Plans.Get(plan.Id)!.ContextId!;
        Assert.Equal(PlanStatus.Running, Plans.Get(plan.Id)!.Status);

        // The backend starts again: nothing but the files on disk survives.
        SqliteConnection.ClearAllPools();
        Restart();
        Plans = new FleetPlanStore(Configuration);
        string? injected = null;
        var secondRun = new FakeStepAgent((_, _, _) =>
        {
            injected = Journal.BuildInjection("hub");
            File.WriteAllText(Path.Combine(_project, "b.txt"), "step two");
            return Task.FromResult("ok");
        });

        await Runner(secondRun, Plans).RunPlanAsync(plan.Id, default);

        Assert.Equal(PlanStatus.Done, Plans.Get(plan.Id)!.Status);
        Assert.Equal(contextId, Plans.Get(plan.Id)!.ContextId);
        Assert.Contains("Keep everything in one module", injected);
        Assert.Contains("Handoff from step 1", injected);
        Assert.Contains(Store.EventsOfKinds(contextId, [FleetContextEventKind.PlanTransition], 50),
            e => ContextText.String(e.Payload, "note")!.Contains("resumed", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task After_a_backend_restart_a_step_not_marked_safe_to_replay_waits_for_the_user_and_then_goes_on()
    {
        PlanRecord plan = Approved(Plans, Step("Step one", "a.txt"), Step("Step two", "b.txt"));
        using var shutdown = new CancellationTokenSource();
        var firstRun = new FakeStepAgent((prompt, _, _) =>
        {
            if (prompt.Contains("(1 of 2)"))
            {
                File.WriteAllText(File1, "one");
                return Task.FromResult("ok");
            }

            shutdown.Cancel();
            throw new OperationCanceledException(shutdown.Token);
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Runner(firstRun).RunPlanAsync(plan.Id, shutdown.Token));

        SqliteConnection.ClearAllPools();
        Restart();
        Plans = new FleetPlanStore(Configuration);
        var secondRun = new FakeStepAgent((_, _, _) =>
        {
            File.WriteAllText(Path.Combine(_project, "b.txt"), "step two");
            return Task.FromResult("ok");
        });

        await Runner(secondRun, Plans).RunPlanAsync(plan.Id, default);

        // Nothing is replayed on its own: the plan pauses with the reason, and the model is not called.
        PlanRecord paused = Plans.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Blocked, paused.Status);
        Assert.Empty(secondRun.Calls);
        Assert.Contains("not marked safe to replay", paused.Steps[1].Note);
        Assert.Contains(paused.Events!, e => e.Kind == RunEventKind.PlanBlocked && e.StepId == 2);

        // The user has looked and approves another run: the step goes again and the plan finishes.
        Plans.Approve(plan.Id, autoRetries: 0);
        await Runner(secondRun, Plans).RunPlanAsync(plan.Id, default);

        Assert.Equal(PlanStatus.Done, Plans.Get(plan.Id)!.Status);
        Assert.Single(secondRun.Calls);
    }
}
