using Microsoft.Agents.AI;
using Microsoft.Extensions.Configuration;

namespace AgentFleet.Tests;

public sealed partial class PlanRunnerTests
{
    [Fact]
    public async Task The_same_failure_with_no_file_changed_is_a_stall_and_climbs_a_rung()
    {
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();
        File.WriteAllText(SourceFile, "old");
        PlanRecord plan = RepairPlan("worker-a", PlanRecoveryScope.AllowHubRescue);
        FakeStepAgent agent = null!;
        agent = new FakeStepAgent((_, _, _) =>
        {
            // The worker says it edited, and rewrites nothing; the hub fixes it.
            if (agent.Calls[^1].Machine == "hub")
            {
                File.WriteAllText(SourceFile, "fixed");
            }

            return Task.FromResult("Edited.");
        });

        await RepairRunner(agent, _ => File.ReadAllText(SourceFile).Contains("fixed", StringComparison.Ordinal)
            ? Pass("check")
            : FailWith("widget::renders"), options, health).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal(["worker-a", "worker-a", "hub"], agent.Calls.Select(call => call.Machine));
        Assert.Single(agent.Sessions);
        PlanRunEvent climb = Assert.Single(after.Events!, runEvent => runEvent.Kind == RunEventKind.RungChanged);
        Assert.Contains("left the same failures and changed no file", climb.Detail);
        Assert.Equal(nameof(FailureClass.Stall), after.Events!.Where(runEvent => runEvent.Kind == RunEventKind.RoundClassified).ElementAt(1).FailureClass);
    }

    [Fact]
    public async Task A_rung_gets_its_round_budget_while_the_failures_keep_changing()
    {
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();
        PlanRecord plan = RepairPlan("worker-a", PlanRecoveryScope.AllowHubRescue);
        int calls = 0;
        FakeStepAgent agent = null!;
        agent = new FakeStepAgent((_, _, _) =>
        {
            // Every worker round edits something new and gets a different failure: progress, but not enough.
            File.WriteAllText(SourceFile, agent.Calls[^1].Machine == "hub" ? "fixed" : $"attempt {++calls}");
            return Task.FromResult("Edited.");
        });

        await RepairRunner(agent, _ =>
        {
            string content = File.ReadAllText(SourceFile);
            return content == "fixed" ? Pass("check") : FailWith($"widget::{content.Replace(' ', '-')}");
        }, options, health).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal(["worker-a", "worker-a", "worker-a", "hub"], agent.Calls.Select(call => call.Machine));
        Assert.Single(agent.Sessions);
        PlanRunEvent climb = Assert.Single(after.Events!, runEvent => runEvent.Kind == RunEventKind.RungChanged);
        Assert.Contains("3 rounds on this rung did not get the check passing", climb.Detail);
    }

    [Fact]
    public async Task The_last_rung_is_a_fresh_conversation_that_starts_from_a_brief_of_the_rounds_before()
    {
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();
        PlanRecord plan = RepairPlan("worker-a", PlanRecoveryScope.AllowHubRescue);
        int calls = 0;
        FakeStepAgent agent = null!;
        agent = new FakeStepAgent((_, _, _) =>
        {
            File.WriteAllText(SourceFile, $"try {++calls}");
            return Task.FromResult($"Tried number {calls}.");
        });

        await RepairRunner(agent, _ => FailWith($"widget::case-{File.ReadAllText(SourceFile).Replace(' ', '-')}"), options, health)
            .RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Blocked, after.Status);
        // Three rounds on the worker, three on the hub in the same conversation, three in a fresh conversation on the hub.
        Assert.Equal(9, agent.Calls.Count);
        Assert.Equal(["worker-a", "worker-a", "worker-a", "hub", "hub", "hub", "hub", "hub", "hub"], agent.Calls.Select(call => call.Machine));
        Assert.Equal(2, agent.Sessions.Count);
        Assert.Equal(6, agent.Sessions[0].Messages.Count);
        Assert.Equal(3, agent.Sessions[1].Messages.Count);
        string brief = agent.Sessions[1].Messages[0].Text;
        Assert.Contains("A conversation before this one", brief);
        Assert.Contains("Round 1 on worker-a: changed a.cs; the check then failed on widget::case-try-1", brief);
        Assert.Contains("It said: \"Tried number 1.\"", brief);
        Assert.Contains("Round 3 on worker-a", brief);
        Assert.Contains("Round 4 on hub", brief);
        Assert.Contains("Round 6 on hub", brief);
        Assert.Contains("Find the root cause first, then fix it", brief);
        Assert.Contains("Overall goal", brief);
        Assert.Contains("9 rounds over 2 attempts", after.Steps[0].Note);
        Assert.Equal(["Rung 2", "Rung 3"], after.Events!.Where(runEvent => runEvent.Kind == RunEventKind.RungChanged).Select(runEvent => $"Rung {runEvent.Rung}"));
        Assert.Contains(after.Events!, runEvent => runEvent.Kind == RunEventKind.PlanBlocked && runEvent.Detail.Contains("repair ladder"));
    }

    [Fact]
    public async Task A_machine_outage_in_the_middle_of_a_conversation_waits_and_sends_the_same_message_again()
    {
        PlanRecord plan = RepairPlan(machine: null, PlanRecoveryScope.WorkerOnly);
        int calls = 0;
        var agent = new FakeStepAgent((_, _, _) =>
        {
            if (++calls == 2)
            {
                throw new HttpRequestException("the worker went away");
            }

            File.WriteAllText(SourceFile, calls == 1 ? "first try" : "fixed");
            return Task.FromResult("Worked.");
        });

        await RepairRunner(agent, _ => File.Exists(SourceFile) && File.ReadAllText(SourceFile).Contains("fixed", StringComparison.Ordinal)
            ? Pass("check")
            : FailWith("widget::renders")).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        FakeStepSession session = Assert.Single(agent.Sessions);
        Assert.Equal(3, session.Messages.Count);
        Assert.Equal(session.Messages[1].Text, session.Messages[2].Text);
        Assert.Contains("Round 2", session.Messages[1].Text);
        Assert.Equal(1, after.Steps[0].Attempts);
        Assert.Equal(1, after.Events!.Count(runEvent => runEvent.Kind == RunEventKind.Waiting));
        Assert.DoesNotContain(after.Events!, runEvent => runEvent.Kind == RunEventKind.RungChanged);
    }

    [Fact]
    public async Task A_restart_keeps_the_rung_and_starts_a_new_conversation_from_a_brief()
    {
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();
        File.WriteAllText(SourceFile, "old");
        PlanRecord plan = RepairPlan("worker-a", PlanRecoveryScope.AllowHubRescue);
        // What the first run left in the log: three rounds on the worker, the climb to the hub, one round there, then the
        // backend stopped between rounds.
        for (int round = 1; round <= 3; round++)
        {
            Store.AddEvent(plan.Id,
                RunEvents.ForStep(1, 1, "standard", RunEventKind.AttemptEnded, $"Model finished after 10 s: Try {round}.")
                    with { Node = "worker-a", ModelNode = "worker-a", Rung = 1, Round = round });
            Store.AddEvent(plan.Id,
                RunEvents.ForStep(1, 1, "standard", RunEventKind.RoundClassified, "Round classified.")
                    with { Node = "worker-a", ModelNode = "worker-a", FailureClass = "CodeProgress", FailureSignature = $"widget::case-{round}", FailureSignatureSize = 1, FilesChanged = 1, ToolCalls = 3, EditToolCalled = true, Rung = 1, Round = round, ChangedFiles = ["a.cs"] });
        }

        Store.AddEvent(plan.Id,
            RunEvents.ForStep(1, 1, "standard", RunEventKind.RungChanged, "Climbing from rung 1 to rung 2.")
                with { Node = "hub", ModelNode = "hub", Rung = 2 });
        Store.AddEvent(plan.Id,
            RunEvents.ForStep(1, 1, "standard", RunEventKind.RoundClassified, "Round classified.")
                with { Node = "hub", ModelNode = "hub", FailureClass = "CodeProgress", FailureSignature = "widget::case-4", FailureSignatureSize = 1, FilesChanged = 1, ToolCalls = 3, EditToolCalled = true, Rung = 2, Round = 1, ChangedFiles = ["a.cs"] });
        Store.AddEvent(plan.Id,
            RunEvents.ForStep(1, 1, "standard", RunEventKind.CheckFailed, "FAILED widget::case-4")
                with { Node = "hub", ModelNode = "hub", Rung = 2, Round = 1 });
        Store.Update(plan.Id, current => current with
        {
            Status = PlanStatus.Running,
            Steps = current.Steps.Select(step => step with { Status = StepStatus.Failed, Attempts = 1 }).ToList()
        });
        FakeStepAgent agent = null!;
        agent = new FakeStepAgent((_, _, _) =>
        {
            File.WriteAllText(SourceFile, "fixed");
            return Task.FromResult("Fixed.");
        });

        await RepairRunner(agent, _ => File.ReadAllText(SourceFile).Contains("fixed", StringComparison.Ordinal)
            ? Pass("check")
            : FailWith("widget::case-5"), options, health).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        (string Tier, string Prompt, string? Machine) first = Assert.Single(agent.Calls);
        Assert.Equal("hub", first.Machine);
        Assert.Contains("A conversation before this one", first.Prompt);
        Assert.Contains("Round 1 on worker-a", first.Prompt);
        Assert.Contains("FAILED widget::case-4", first.Prompt);
        Assert.Equal(2, after.Steps[0].Attempts);
        // The step went on from rung 2, round 2: the restart did not give it a fresh ladder.
        PlanRunEvent resumedRound = after.Events!.Last(runEvent => runEvent.Kind == RunEventKind.RoundClassified);
        Assert.Equal(2, resumedRound.Rung);
        Assert.Equal(2, resumedRound.Round);
    }

    [Fact]
    public async Task A_rung_with_a_spent_budget_at_restart_climbs_before_the_first_message()
    {
        File.WriteAllText(SourceFile, "old");
        PlanRecord plan = RepairPlan(machine: null, PlanRecoveryScope.WorkerOnly);
        for (int round = 1; round <= RepairLadder.DefaultRoundsPerRung; round++)
        {
            Store.AddEvent(plan.Id,
                RunEvents.ForStep(1, 1, "standard", RunEventKind.RoundClassified, "Round classified.")
                    with { Node = "worker-a", ModelNode = "worker-a", FailureClass = "CodeProgress", FailureSignature = $"widget::case-{round}", FailureSignatureSize = 1, FilesChanged = 1, ToolCalls = 3, EditToolCalled = true, Rung = 1, Round = round, ChangedFiles = ["a.cs"] });
        }

        Store.Update(plan.Id, current => current with
        {
            Status = PlanStatus.Running,
            Steps = current.Steps.Select(step => step with { Status = StepStatus.Failed, Attempts = 1 }).ToList()
        });
        var agent = new FakeStepAgent((_, _, _) =>
        {
            File.WriteAllText(SourceFile, "fixed");
            return Task.FromResult("Fixed.");
        });

        await RepairRunner(agent, _ => File.ReadAllText(SourceFile).Contains("fixed", StringComparison.Ordinal)
            ? Pass("check")
            : FailWith("widget::case-9")).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        PlanRunEvent climb = Assert.Single(after.Events!, runEvent => runEvent.Kind == RunEventKind.RungChanged);
        Assert.Equal(3, climb.Rung);
        Assert.Contains("A conversation before this one", Assert.Single(agent.Calls).Prompt);
    }

    [Fact]
    public async Task A_parallel_group_retry_continues_the_conversation_of_its_first_attempt()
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
            new PlanStepInput("validate everything", "detail", ["a.cs"], "check all", "standard")
        ])).Id, recoveryScope: PlanRecoveryScope.WorkerOnly, autoRetries: 0)!;
        int firstChecks = 0;
        var agent = new FakeStepAgent((prompt, _, _) =>
        {
            string name = prompt.Contains("write the first file", StringComparison.Ordinal) ? "one.txt"
                : prompt.Contains("write the second file", StringComparison.Ordinal) ? "two.txt" : "a.cs";
            File.WriteAllText(Path.Combine(ProjectDirectory, name), "content " + Guid.NewGuid());
            return Task.FromResult("Wrote " + name);
        });

        await RepairRunner(agent, command => command switch
        {
            "check one" when ++firstChecks == 1 => FailWith("one::exists"),
            _ => Pass(command)
        }, options, health).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Contains(after.Events!, runEvent => runEvent.Kind == RunEventKind.ParallelStarted);
        FakeStepSession firstStepSession = Assert.Single(agent.Sessions, session => session.Messages[0].Text.Contains("(1 of 3): write the first file", StringComparison.Ordinal));
        Assert.Equal(2, firstStepSession.Messages.Count);
        Assert.Contains("FAILED one::exists", firstStepSession.Messages[1].Text);
        Assert.Equal(1, after.Steps[0].Attempts);
    }
}
