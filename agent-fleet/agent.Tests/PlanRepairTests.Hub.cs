using Microsoft.Extensions.AI;
using Microsoft.Agents.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

public sealed partial class PlanRunnerTests
{
    [Fact]
    public async Task A_worker_that_never_edits_goes_to_the_hub_after_one_round_in_the_same_conversation()
    {
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();
        PlanRecord plan = RepairPlan("worker-a", PlanRecoveryScope.AllowHubRescue);
        FakeStepAgent agent = null!;
        agent = new FakeStepAgent((_, _, _) =>
        {
            // Only the hub's model fixes the file; the worker reads and says it is done.
            if (agent.Calls[^1].Machine == "hub")
            {
                File.WriteAllText(SourceFile, "fixed");
            }

            return Task.FromResult("Looked at it.");
        })
        {
            ToolsOf = call => call.Machine == "hub" ? (4, true) : (2, false)
        };

        await RepairRunner(agent, _ => File.Exists(SourceFile) && File.ReadAllText(SourceFile).Contains("fixed", StringComparison.Ordinal)
            ? Pass("check")
            : FailWith("widget::renders"), options, health).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal(["worker-a", "hub"], agent.Calls.Select(call => call.Machine));
        FakeStepSession session = Assert.Single(agent.Sessions);
        Assert.Contains("A more capable model (the hub) has taken over", session.Messages[1].Text);
        Assert.Contains("FAILED widget::renders", session.Messages[1].Text);
        PlanRunEvent climb = Assert.Single(after.Events!, runEvent => runEvent.Kind == RunEventKind.RungChanged);
        Assert.Equal(2, climb.Rung);
        Assert.Equal("hub", climb.ModelNode);
        Assert.Contains("rung 1", climb.Detail);
        Assert.Contains("rung 2", climb.Detail);
        Assert.Contains("made no edit and changed no file", climb.Detail);
        Assert.Equal(1, after.Steps[0].Attempts);

        // The morning report says how far up the ladder the step had to go.
        string report = FleetPlanStore.ToReportMarkdown(after);
        Assert.Contains("Repair ladder: 1 failed round, reached rung 2 (the hub model, same conversation)", report);
        Assert.Contains("attempt 1, rung 1 round 1", report);
        Assert.Contains("attempt 1, rung 2", report);
    }

    [Fact]
    public async Task Conservative_mode_skips_the_hub_rung_and_records_why()
    {
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();
        PlanRecord plan = RepairPlan("worker-a", PlanRecoveryScope.AllowHubRescue);
        FleetModeService mode = ModeService(FleetMode.Conservative);
        int calls = 0;
        var agent = new FakeStepAgent((_, _, _) =>
        {
            File.WriteAllText(SourceFile, ++calls == 1 ? "partial" : "fixed");
            return Task.FromResult("Tried.");
        });

        await RepairRunner(agent, _ => File.Exists(SourceFile) && File.ReadAllText(SourceFile) == "fixed"
            ? Pass("check") : FailWith("widget::renders"), options, health, roundsPerRung: 1, modeService: mode)
            .RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal(["worker-a", "worker-a"], agent.Calls.Select(call => call.Machine));
        PlanRunEvent climb = Assert.Single(after.Events!, runEvent => runEvent.Kind == RunEventKind.RungChanged);
        Assert.Equal(RepairLadder.FreshRung, climb.Rung);
        Assert.Contains("Hub rescue is off while Hub mode is Conservative", climb.Detail);
        Assert.DoesNotContain(after.Events!, runEvent => runEvent.ModelNode == "hub" || runEvent.Node == "hub");
    }

    [Fact]
    public async Task The_run_log_names_the_hub_mode_at_the_start_and_when_it_changes_during_the_run()
    {
        PlanRecord plan = RepairPlan("worker-a", PlanRecoveryScope.AllowHubRescue);
        FleetModeService mode = ModeService(FleetMode.Aggressive);
        int calls = 0;
        var agent = new FakeStepAgent((_, _, _) =>
        {
            // Someone switches the mode while the first round runs.
            if (++calls == 1) mode.SetMode(FleetMode.Conservative);
            File.WriteAllText(SourceFile, calls == 1 ? "partial" : "fixed");
            return Task.FromResult("Tried.");
        });

        await RepairRunner(agent, _ => File.ReadAllText(SourceFile) == "fixed" ? Pass("check") : FailWith("widget::renders"),
            modeService: mode).RunPlanAsync(plan.Id, default);

        PlanRunEvent[] logged = Store.Get(plan.Id)!.Events!.Where(runEvent => runEvent.Kind == "fleet-mode").ToArray();
        Assert.Equal(2, logged.Length);
        Assert.Contains("Hub mode at the start of the run: aggressive", logged[0].Detail, StringComparison.Ordinal);
        Assert.Contains("Hub mode changed from aggressive to conservative", logged[1].Detail, StringComparison.Ordinal);
        Assert.NotNull(logged[1].StepId);
    }

    [Fact]
    public async Task Aggressive_mode_keeps_the_hub_rung_available()
    {
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();
        PlanRecord plan = RepairPlan("worker-a", PlanRecoveryScope.AllowHubRescue);
        FleetModeService mode = ModeService(FleetMode.Aggressive);
        FakeStepAgent agent = null!;
        agent = new FakeStepAgent((_, _, _) =>
        {
            if (agent.Calls[^1].Machine == "hub")
                File.WriteAllText(SourceFile, "fixed");
            return Task.FromResult("Tried.");
        })
        {
            ToolsOf = call => call.Machine == "hub" ? (4, true) : (2, false)
        };

        await RepairRunner(agent, _ => File.Exists(SourceFile) && File.ReadAllText(SourceFile) == "fixed"
            ? Pass("check") : FailWith("widget::renders"), options, health, roundsPerRung: 1, modeService: mode)
            .RunPlanAsync(plan.Id, default);

        Assert.Equal(PlanStatus.Done, Store.Get(plan.Id)!.Status);
        Assert.Equal(["worker-a", "hub"], agent.Calls.Select(call => call.Machine));
        Assert.Equal(RepairLadder.HubRung, Assert.Single(Store.Get(plan.Id)!.Events!, e => e.Kind == RunEventKind.RungChanged).Rung);
    }

    [Fact]
    public async Task Aggressive_mode_does_not_override_worker_only_scope()
    {
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();
        PlanRecord plan = RepairPlan("worker-a", PlanRecoveryScope.WorkerOnly);
        FleetModeService mode = ModeService(FleetMode.Aggressive);
        int calls = 0;
        var agent = new FakeStepAgent((_, _, _) =>
        {
            File.WriteAllText(SourceFile, ++calls == 1 ? "partial" : "fixed");
            return Task.FromResult("Tried.");
        });

        await RepairRunner(agent, _ => File.Exists(SourceFile) && File.ReadAllText(SourceFile) == "fixed"
            ? Pass("check") : FailWith("widget::renders"), options, health, roundsPerRung: 1, modeService: mode)
            .RunPlanAsync(plan.Id, default);

        Assert.Equal(PlanStatus.Done, Store.Get(plan.Id)!.Status);
        Assert.Equal(["worker-a", "worker-a"], agent.Calls.Select(call => call.Machine));
        Assert.DoesNotContain(Store.Get(plan.Id)!.Events!, runEvent => runEvent.ModelNode == "hub" || runEvent.Node == "hub");
    }

    [Fact]
    public async Task A_mode_change_applies_to_the_next_step_rescue_decision()
    {
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();
        FleetModeService mode = ModeService(FleetMode.Conservative);
        PlanStepInput[] steps =
        [
            new("first", "Write the first file.", ["first.cs"], "check first", "standard"),
            new("second", "Write the second file.", ["second.cs"], "check second", "standard")
        ];
        PlanRecord plan = Store.Create("Flip mode", "Complete two steps", ProjectDirectory, ["first", "second"], ["q?"], ["r"],
            null, null, steps, PlanRecoveryScope.AllowHubRescue);
        plan = Store.SelectMachine(plan.Id, 1, "worker-a", out string? firstError)!;
        Assert.Null(firstError);
        plan = Store.SelectMachine(plan.Id, 2, "worker-a", out string? secondError)!;
        Assert.Null(secondError);
        plan = Store.Approve(plan.Id, recoveryScope: PlanRecoveryScope.AllowHubRescue, autoRetries: 0, review: PlanSecondOpinion.Off)!;
        string firstFile = Path.Combine(ProjectDirectory, "first.cs");
        string secondFile = Path.Combine(ProjectDirectory, "second.cs");
        FakeStepAgent agent = null!;
        agent = new FakeStepAgent((_, _, _) =>
        {
            if (agent.Calls.Count == 1)
                File.WriteAllText(firstFile, "fixed");
            else
                File.WriteAllText(secondFile, agent.Calls[^1].Machine == "hub" ? "fixed" : "partial");
            return Task.FromResult("Tried.");
        });

        await RepairRunner(agent, command => command switch
        {
            "check first" => SetAggressiveAndPass(mode),
            // The last step's check also runs once the first step's own check passes, before the second step is written; this
            // test is about the second step's rescue, so the first step is let through.
            "check second" when agent.Calls.Count == 1 => Pass(command),
            "check second" when File.Exists(secondFile) && File.ReadAllText(secondFile) == "fixed" => Pass(command),
            _ => FailWith("widget::renders")
        }, options, health, roundsPerRung: 1, modeService: mode).RunPlanAsync(plan.Id, default);

        Assert.Equal(PlanStatus.Done, Store.Get(plan.Id)!.Status);
        Assert.Equal(["worker-a", "worker-a", "hub"], agent.Calls.Select(call => call.Machine));
    }

    private static string SetAggressiveAndPass(FleetModeService mode)
    {
        mode.SetMode(FleetMode.Aggressive);
        return Pass("check first");
    }

    [Fact]
    public async Task Conservative_mode_does_not_route_a_failed_worker_model_to_the_hub()
    {
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();
        PlanRecord plan = RepairPlan("worker-a", PlanRecoveryScope.AllowHubRescue);
        FleetModeService mode = ModeService(FleetMode.Conservative);
        int calls = 0;
        var agent = new FakeStepAgent((_, _, _) =>
        {
            if (++calls == 1)
                throw new HttpRequestException("worker model unavailable");
            File.WriteAllText(SourceFile, "fixed");
            return Task.FromResult("Recovered.");
        });

        await RepairRunner(agent, _ => File.Exists(SourceFile) && File.ReadAllText(SourceFile) == "fixed"
            ? Pass("check") : FailWith("widget::renders"), options, health, modeService: mode)
            .RunPlanAsync(plan.Id, default);

        Assert.Equal(PlanStatus.Done, Store.Get(plan.Id)!.Status);
        Assert.All(agent.Calls, call => Assert.Equal("worker-a", call.Machine));
        Assert.DoesNotContain(Store.Get(plan.Id)!.Events!, runEvent => runEvent.ModelNode == "hub" || runEvent.Node == "hub");
    }

    [Fact]
    public async Task With_worker_only_scope_the_hub_is_never_called_and_the_step_stops_after_a_fresh_start_with_a_brief()
    {
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();
        PlanRecord plan = RepairPlan("worker-a", PlanRecoveryScope.WorkerOnly);
        FakeStepAgent agent = null!;
        agent = new FakeStepAgent((_, _, _) =>
        {
            if (agent.Calls[^1].Machine == "hub")
            {
                File.WriteAllText(SourceFile, "fixed");
            }

            return Task.FromResult("Looked at it.");
        })
        {
            ToolsOf = _ => (2, false)
        };

        await RepairRunner(agent, _ => File.Exists(SourceFile) ? Pass("check") : FailWith("widget::renders"), options, health)
            .RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.DoesNotContain(agent.Calls, call => call.Machine == "hub");
        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.Equal(StepStatus.Parked, after.Steps[0].Status);
        // The worker's round changed nothing, so the step moved on at once, to a new conversation on a worker that
        // knows what was tried; that one changed nothing either and the ladder ended.
        Assert.Equal(2, agent.Sessions.Count);
        Assert.Contains("A conversation before this one", agent.Sessions[1].Messages[0].Text);
        Assert.Contains("Round 1 on worker-a", agent.Sessions[1].Messages[0].Text);
        PlanRunEvent climb = Assert.Single(after.Events!, runEvent => runEvent.Kind == RunEventKind.RungChanged);
        Assert.Equal(3, climb.Rung);
        Assert.Contains("a fresh conversation with a brief", climb.Detail);
        Assert.Contains("worker-a", climb.Detail);
    }

    [Fact]
    public void A_plan_with_no_recorded_scope_is_approved_with_hub_rescue_allowed()
    {
        // A plan created with no scope and approved with no scope argument gets AllowHubRescue.
        PlanRecord plan = Store.Create("Plan", "goal", ProjectDirectory, ["a"], ["q?"], ["r"], null, null,
            [Step("one", "dotnet build", "standard")]);
        PlanRecord approved = Store.Approve(plan.Id, autoRetries: 0)!;
        Assert.Equal(PlanRecoveryScope.AllowHubRescue, approved.RecoveryScope);

        // A plan approved with an explicit WorkerOnly scope gets WorkerOnly.
        PlanRecord plan2 = Store.Create("Plan2", "goal", ProjectDirectory, ["a"], ["q?"], ["r"], null, null,
            [Step("one", "dotnet build", "standard")]);
        PlanRecord approved2 = Store.Approve(plan2.Id, recoveryScope: PlanRecoveryScope.WorkerOnly, autoRetries: 0)!;
        Assert.Equal(PlanRecoveryScope.WorkerOnly, approved2.RecoveryScope);

        // A plan created with a stored scope keeps it when approved without a scope argument.
        PlanRecord plan3 = Store.Create("Plan3", "goal", ProjectDirectory, ["a"], ["q?"], ["r"], null, null,
            [Step("one", "dotnet build", "standard")], recoveryScope: PlanRecoveryScope.WorkerOnly);
        PlanRecord approved3 = Store.Approve(plan3.Id, autoRetries: 0)!;
        Assert.Equal(PlanRecoveryScope.WorkerOnly, approved3.RecoveryScope);
    }

    [Fact]
    public async Task A_worker_that_times_out_with_edits_hands_the_step_to_the_hub_at_once_when_rescue_is_allowed()
    {
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();
        PlanRecord plan = RepairPlan("worker-a", PlanRecoveryScope.AllowHubRescue);
        FakeStepAgent agent = null!;
        agent = new FakeStepAgent(async (_, _, ct) =>
        {
            if (agent.Calls[^1].Machine == "worker-a")
            {
                File.WriteAllText(SourceFile, "partial");
                await Task.Delay(Timeout.Infinite, ct);
            }
            else if (agent.Calls[^1].Machine == "hub")
            {
                File.WriteAllText(SourceFile, "fixed");
            }

            return "Worked on it.";
        });

        await RepairRunner(agent, _ => File.ReadAllText(SourceFile).Contains("fixed", StringComparison.Ordinal)
            ? Pass("check")
            : FailWith("widget::renders"), options, health, attemptTimeout: TimeSpan.FromMilliseconds(300))
            .RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal(["worker-a", "hub"], agent.Calls.Select(c => c.Machine));
        PlanRunEvent climb = Assert.Single(after.Events!, runEvent => runEvent.Kind == RunEventKind.RungChanged);
        Assert.Equal(2, climb.Rung);
        Assert.Contains("ran out of time", climb.Detail);
    }

    [Fact]
    public async Task A_worker_only_plan_whose_worker_times_out_keeps_its_worker_for_the_next_round()
    {
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();
        PlanRecord plan = RepairPlan("worker-a", PlanRecoveryScope.WorkerOnly);
        int calls = 0;
        FakeStepAgent agent = null!;
        agent = new FakeStepAgent(async (_, _, ct) =>
        {
            int callNumber = ++calls;
            if (callNumber == 1)
            {
                File.WriteAllText(SourceFile, "partial");
                await Task.Delay(Timeout.Infinite, ct);
            }
            else
            {
                File.WriteAllText(SourceFile, "fixed");
            }

            return "Worked on it.";
        });

        await RepairRunner(agent, _ => File.ReadAllText(SourceFile).Contains("fixed", StringComparison.Ordinal)
            ? Pass("check")
            : FailWith("widget::renders"), options, health, attemptTimeout: TimeSpan.FromMilliseconds(300))
            .RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.All(agent.Calls, call => Assert.Equal("worker-a", call.Machine));
        Assert.DoesNotContain(after.Events!, runEvent => runEvent.Kind == RunEventKind.RungChanged);
    }

    [Fact]
    public async Task A_model_call_that_gets_no_reply_is_reported_as_that_and_not_as_the_attempt_running_out_of_time()
    {
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();
        PlanRecord plan = RepairPlan("worker-a", PlanRecoveryScope.WorkerOnly);
        int calls = 0;
        var agent = new FakeStepAgent((_, _, _) =>
        {
            if (++calls == 1)
            {
                // What an HttpClient raises when its timeout passes while the model is still writing.
                throw new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout of 900 seconds elapsing.");
            }

            File.WriteAllText(SourceFile, "fixed");
            return Task.FromResult("Worked on it.");
        });

        await RepairRunner(agent, _ => File.Exists(SourceFile) && File.ReadAllText(SourceFile).Contains("fixed", StringComparison.Ordinal)
            ? Pass("check")
            : FailWith("widget::renders"), options, health).RunPlanAsync(plan.Id, default);

        PlanRunEvent timedOut = Assert.Single(Store.Get(plan.Id)!.Events!, runEvent => runEvent.Kind == RunEventKind.TimedOut);
        Assert.Contains("got no reply within 15 minutes", timedOut.Detail);
        Assert.Contains("too long to finish", timedOut.Detail);
        Assert.DoesNotContain("ran out of time", timedOut.Detail);
    }
}
