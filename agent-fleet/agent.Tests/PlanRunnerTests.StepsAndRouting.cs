using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.AI;

namespace AgentFleet.Tests;

public sealed partial class PlanRunnerTestsStepsAndRouting : PlanRunnerTestBase
{
    [Fact]
    public void Aggressive_mode_routes_unpinned_models_to_hub_without_changing_the_worker_workspace()
    {
        Assert.Equal("primary", MachineAssignment.ModelMachineFor(FleetMode.Aggressive, null, "worker-a", "primary"));
        Assert.Equal("worker-a", MachineAssignment.ModelMachineFor(FleetMode.Conservative, null, "worker-a", "primary"));
        Assert.Equal("worker-b", MachineAssignment.ModelMachineFor(FleetMode.Aggressive, "worker-b", "worker-a", "primary"));
    }

    [Fact]
    public async Task Steps_run_in_order_each_on_its_own_tier_and_the_plan_finishes()
    {
        PlanRecord plan = ApprovedPlan(Step("first", tier: "light"), Step("second", tier: "heavy"));
        FakeStepAgent agent = FakeStepAgent.Replying("Did the thing.\n\n_— via worker1_");

        await Runner(agent, Pass).RunPlanAsync(plan.Id, default);

        Assert.Equal(["light", "heavy"], agent.Calls.Select(call => call.Tier));
        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.All(after.Steps, step => Assert.Equal(StepStatus.Done, step.Status));
        Assert.All(after.Steps, step => Assert.Equal("Did the thing.", step.Note));
    }

    [Fact]
    public async Task Each_step_prompt_carries_only_that_step_the_marker_and_how_it_will_be_checked()
    {
        PlanRecord plan = ApprovedPlan(Step("alpha", verify: "dotnet build"), Step("beta", verify: "dotnet test"));
        FakeStepAgent agent = FakeStepAgent.Replying("ok");

        await Runner(agent, Pass).RunPlanAsync(plan.Id, default);

        string first = agent.Calls[0].Prompt;
        Assert.Contains("(1 of 2): alpha", first);
        Assert.Contains("dotnet build", first);
        Assert.Contains($"[plan:{plan.Id}]", first);
        Assert.DoesNotContain("beta", first);

        string second = agent.Calls[1].Prompt;
        Assert.Contains("(2 of 2): beta", second);
        Assert.Contains("Already done in earlier steps", second);
        Assert.Contains("1. alpha: ok", second);
    }

    [Fact]
    public async Task A_failing_check_retries_at_the_requested_tier_with_the_real_output()
    {
        PlanRecord plan = ApprovedPlan(Step("build it", tier: "standard"));
        int verifications = 0;
        FakeStepAgent agent = FakeStepAgent.Replying();

        await Runner(agent, command => ++verifications < 3 ? Fail(command) : Pass(command)).RunPlanAsync(plan.Id, default);

        Assert.Equal(["standard", "standard", "standard"], agent.Calls.Select(call => call.Tier));
        Assert.DoesNotContain("did not pass", agent.Calls[0].Prompt);
        Assert.Contains("did not pass", agent.Calls[1].Prompt);
        Assert.Contains("CS1002", agent.Calls[1].Prompt);
        Assert.Contains("CS1002", agent.Calls[2].Prompt);
        Assert.Equal(PlanStatus.Done, Store.Get(plan.Id)!.Status);
    }

    [Fact]
    public async Task Each_conversation_is_recorded_on_the_step_when_it_starts_not_when_it_is_checked()
    {
        PlanRecord plan = ApprovedPlan(Step("build it"));
        var seenWhileWorking = new List<int>();
        // The first conversation only reads (a round that changes nothing), so the ladder starts a second one. An attempt
        // is a conversation: rounds inside it do not count again.
        FakeStepAgent agent = new((_, _, _) =>
        {
            seenWhileWorking.Add(Store.Get(plan.Id)!.Steps[0].Attempts);
            return Task.FromResult("Done.");
        })
        {
            ToolsOf = call => (1, call.Session > 0)
        };
        int checks = 0;

        await Runner(agent, command => command.StartsWith("git ", StringComparison.Ordinal)
            ? Pass(command)
            : ++checks switch { 1 => "Exit code: 1\nerror CS1002: ; expected", 2 => "Exit code: 1\nerror CS1003: syntax error", _ => Pass(command) })
            .RunPlanAsync(plan.Id, default);

        Assert.Equal([1, 2, 2], seenWhileWorking);
        Assert.Equal(2, Store.Get(plan.Id)!.Steps[0].Attempts);
        Assert.Equal(2, agent.Sessions.Count);
    }

    [Fact]
    public async Task A_user_selected_machine_is_used_without_changing_the_step_tier()
    {
        PlanRecord plan = NewPlan(Step("build it", tier: "light"));
        PlanRecord? routed = Store.SelectMachine(plan.Id, 1, "worker-b", out string? error);
        Assert.Null(error);
        Assert.Equal("worker-b", routed!.Steps[0].Machine);
        plan = Store.Approve(plan.Id, autoRetries: 0)!;
        FakeStepAgent agent = FakeStepAgent.Replying();

        await Runner(agent, Pass).RunPlanAsync(plan.Id, default);

        Assert.Equal("light", agent.Calls.Single().Tier);
        Assert.Equal("worker-b", agent.Calls.Single().Machine);
        // The chosen machine is the step's workspace route; the model route is a separate field.
        Assert.Contains(Store.Get(plan.Id)!.Events!, e => e.Kind == RunEventKind.MachineSelected && e.WorkspaceNode == "worker-b");
    }

    [Fact]
    public void A_ready_pending_step_can_be_routed_while_the_plan_is_running()
    {
        PlanRecord plan = ApprovedPlan(Step("first", tier: "standard"), Step("next", tier: "light"));
        Store.Update(plan.Id, current => current with
        {
            Status = PlanStatus.Running,
            Steps = current.Steps.Select((step, index) => index == 0
                ? step with { Status = StepStatus.Done, CompletedUtc = DateTimeOffset.UtcNow }
                : step with { Status = StepStatus.Pending }).ToList()
        });

        PlanRecord? routed = Store.SelectMachine(plan.Id, 2, "worker-a", out string? error);

        Assert.Null(error);
        Assert.Equal("worker-a", routed!.Steps[1].Machine);
        Assert.Equal("light", routed.Steps[1].Tier);
    }

    [Fact]
    public async Task A_blocked_failed_step_can_be_routed_before_retry_but_a_running_or_waiting_step_cannot()
    {
        PlanRecord plan = ApprovedPlan(Step("fails"), Step("waits"));
        await Runner(FakeStepAgent.Replying(), Fail).RunPlanAsync(plan.Id, default);

        PlanRecord? routed = Store.SelectMachine(plan.Id, 1, "worker-a", out string? failedError);
        Assert.Null(failedError);
        Assert.Equal("worker-a", routed!.Steps[0].Machine);
        Assert.NotNull(Store.SelectMachine(plan.Id, 2, "worker-a", out string? waitingError));
        Assert.NotNull(waitingError);

        Store.Update(plan.Id, current => current with
        {
            Status = PlanStatus.Running,
            Steps = current.Steps.Select((step, index) => index == 0
                ? step with { Status = StepStatus.Running }
                : step with { Status = StepStatus.Pending }).ToList()
        });
        Assert.NotNull(Store.SelectMachine(plan.Id, 1, "hub", out string? runningError));
        Assert.NotNull(runningError);
    }

    [Fact]
    public void A_pending_parallel_step_cannot_be_moved_after_its_group_has_started()
    {
        PlanRecord plan = ApprovedPlan(Step("first parallel task", tier: "standard"), Step("second parallel task", tier: "light"));
        Store.Update(plan.Id, current => current with
        {
            Status = PlanStatus.Running,
            Steps = current.Steps.Select((step, index) => step with
            {
                ParallelGroup = "pair",
                Status = index == 0 ? StepStatus.Running : StepStatus.Pending
            }).ToList()
        });

        Assert.NotNull(Store.SelectMachine(plan.Id, 2, "worker-b", out string? error));
        Assert.NotNull(error);
    }

    [Fact]
    public async Task A_step_that_never_passes_blocks_the_plan_and_leaves_later_steps_untouched()
    {
        PlanRecord plan = ApprovedPlan(Step("hard one"), Step("never reached"));
        FakeStepAgent agent = FakeStepAgent.Replying();

        await Runner(agent, Fail).RunPlanAsync(plan.Id, default);

        // Without a hub to climb to: the worker's rounds, then a fresh conversation with a brief, each with its round budget.
        Assert.Equal(2 * RepairLadder.DefaultRoundsPerRung, agent.Calls.Count);
        Assert.Equal(2, agent.Sessions.Count);
        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.Equal(StepStatus.Parked, after.Steps[0].Status);
        Assert.Contains("attempts", after.Steps[0].Note);
        Assert.Equal(StepStatus.Pending, after.Steps[1].Status);
    }

    [Fact]
    public async Task A_model_error_counts_as_an_attempt_and_is_retried_without_running_the_check()
    {
        PlanRecord plan = ApprovedPlan(Step("flaky"));
        int calls = 0;
        var agent = new FakeStepAgent((_, _, _) => ++calls == 1 ? throw new InvalidOperationException("node went away") : Task.FromResult("fine"));
        int verifications = 0;

        // The end-of-run "what changed" lookup is a command too, so count only the step's own check.
        await Runner(agent, command => { if (command != "git status --short") verifications++; return Pass(command); }).RunPlanAsync(plan.Id, default);

        Assert.Equal(2, agent.Calls.Count);
        Assert.Equal(1, verifications);
        Assert.Contains("node went away", agent.Calls[1].Prompt);
        Assert.Equal(PlanStatus.Done, Store.Get(plan.Id)!.Status);
    }

    [Fact]
    public async Task Each_model_round_persists_its_failure_class_and_tool_summary()
    {
        PlanRecord plan = ApprovedPlan(Step("build it"));
        int checks = 0;
        var agent = new FakeStepAgent((_, _, _) => Task.FromResult("Worked on the build."), toolCalls: 3, editToolCalled: true);

        await Runner(agent, _ => ++checks == 1 ? "Exit code: 1\nerror CS1002: ; expected" : Pass("build"))
            .RunPlanAsync(plan.Id, default);

        PlanRunEvent[] rounds = Store.Get(plan.Id)!.Events!
            .Where(runEvent => runEvent.Kind == RunEventKind.RoundClassified)
            .ToArray();
        Assert.Equal(2, rounds.Length);
        Assert.Equal(nameof(FailureClass.CodeProgress), rounds[0].FailureClass);
        Assert.Equal("CS1002", rounds[0].FailureSignature);
        Assert.Equal(1, rounds[0].FailureSignatureSize);
        Assert.Equal(0, rounds[0].FilesChanged);
        Assert.Equal(3, rounds[0].ToolCalls);
        Assert.True(rounds[0].EditToolCalled);
        Assert.Equal("Passed", rounds[1].FailureClass);
    }

    [Fact]
    public async Task Round_classified_events_record_the_configured_model_and_context_ceiling()
    {
        FleetNodeConfig worker = new("worker-a", "http://worker.example.test/v1", "model-example:latest", "worker", "standard",
            ContextLength: 16_384);
        FleetOptions options = OptionsWithNodes(worker);
        PlanRecord plan = NewPlan(Step("build it", tier: "standard"));
        plan = Store.SelectMachine(plan.Id, 1, "worker-a", out string? selectionError)!;
        Assert.Null(selectionError);
        plan = Store.Approve(plan.Id, autoRetries: 0)!;

        await Runner(FakeStepAgent.Replying(), Pass, fleetOptions: options).RunPlanAsync(plan.Id, default);

        PlanRunEvent round = Assert.Single(Store.Get(plan.Id)!.Events!, runEvent => runEvent.Kind == RunEventKind.RoundClassified);
        Assert.Equal("model-example:latest", round.Model);
        Assert.Equal(16_384, round.ContextCeiling);
    }

    [Fact]
    public async Task A_round_records_the_loop_guard_note_count_from_the_step_session()
    {
        PlanRecord plan = ApprovedPlan(Step("build it"));
        var agent = new FakeStepAgent((_, _, _) => Task.FromResult("Worked on the build."))
        {
            LoopGuardNotesOf = _ => 2,
        };

        await Runner(agent, Pass).RunPlanAsync(plan.Id, default);

        PlanRunEvent round = Assert.Single(Store.Get(plan.Id)!.Events!, runEvent => runEvent.Kind == RunEventKind.RoundClassified);
        Assert.Equal(2, round.LoopGuardNotes);
    }

    [Fact]
    public void A_step_session_counts_tool_results_containing_the_guard_marker()
    {
        string marker = ToolLoopGuard.Marker;
        ChatMessage[] messages =
        [
            new(ChatRole.Tool, [new FunctionResultContent("call-a", $"output {marker}")]),
            new(ChatRole.Tool, [new FunctionResultContent("call-b", "clean output")]),
            new(ChatRole.Tool, [new FunctionResultContent("call-c", $"first {marker}; second {marker}")]),
            new(ChatRole.Assistant, [new Microsoft.Extensions.AI.TextContent($"mention {marker} in prose")]),
        ];

        Assert.Equal(2, FleetStepSession.CountLoopGuardNotes(messages));
    }
}
