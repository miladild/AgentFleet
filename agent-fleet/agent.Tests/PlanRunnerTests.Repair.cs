using Microsoft.Agents.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

/// <summary>
/// The repair loop of the plan runner: a failing check goes back into the conversation the model already has, and a
/// step that stops getting better climbs the ladder (worker, hub in the same conversation, a fresh start with a brief).
/// The project folder is real and git is faked, so "the model changed a file" is something the runner can see.
/// </summary>
public sealed partial class PlanRunnerTestsRepair : PlanRunnerTestBase
{
    [Fact]
    public async Task A_failing_check_goes_back_into_the_same_conversation_and_the_first_prompt_is_not_sent_again()
    {
        PlanRecord plan = RepairPlan(machine: null, PlanRecoveryScope.WorkerOnly);
        int calls = 0;
        var agent = new FakeStepAgent((_, _, _) =>
        {
            File.WriteAllText(SourceFile, ++calls == 1 ? "first try" : "fixed");
            return Task.FromResult("Worked on it.");
        });

        await RepairRunner(agent, _ => File.ReadAllText(SourceFile).Contains("fixed", StringComparison.Ordinal)
            ? Pass("check")
            : FailWith("widget::renders", "widget::clicks")).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        FakeStepSession session = Assert.Single(agent.Sessions);
        Assert.Equal(2, session.Messages.Count);
        Assert.Contains("Overall goal", session.Messages[0].Text);
        Assert.DoesNotContain("Overall goal", session.Messages[1].Text);
        Assert.Contains("FAILED widget::renders", session.Messages[1].Text);
        Assert.Contains("Round 2", session.Messages[1].Text);
        Assert.Contains("a.cs", session.Messages[1].Text);
        Assert.Equal(1, after.Steps[0].Attempts);
        Assert.DoesNotContain(after.Events!, runEvent => runEvent.Kind == RunEventKind.RungChanged);
        PlanRunEvent[] rounds = after.Events!.Where(runEvent => runEvent.Kind == RunEventKind.RoundClassified).ToArray();
        Assert.Equal([1, 2], rounds.Select(runEvent => runEvent.Round));
        Assert.All(rounds, runEvent => Assert.Equal(1, runEvent.Rung));
        Assert.Equal(["a.cs"], rounds[0].ChangedFiles);
        Assert.Equal("Passed", rounds[1].FailureClass);
    }

    private async Task<string> SecondRoundMessage(HarnessOptions? harness)
    {
        PlanRecord plan = RepairPlan(machine: null, PlanRecoveryScope.WorkerOnly);
        int calls = 0;
        var agent = new FakeStepAgent((_, _, _) =>
        {
            File.WriteAllText(SourceFile, ++calls == 1 ? "first try" : "fixed");
            return Task.FromResult("Worked on it.");
        });

        await RepairRunner(agent, _ => File.ReadAllText(SourceFile).Contains("fixed", StringComparison.Ordinal)
            ? Pass("check")
            : FailWith("widget::renders", "widget::clicks"), harness: harness).RunPlanAsync(plan.Id, default);

        return Assert.Single(agent.Sessions).Messages[1].Text;
    }

    [Fact]
    public async Task A_repair_round_starts_with_the_packet_and_keeps_the_checks_output_whole()
    {
        string message = await SecondRoundMessage(null);

        Assert.StartsWith("STEP", message, StringComparison.Ordinal);
        Assert.Contains("FILES YOU MAY WRITE", message, StringComparison.Ordinal);
        Assert.Contains("ALREADY TRIED", message, StringComparison.Ordinal);
        Assert.Contains("CHECK OUTPUT (as printed):", message, StringComparison.Ordinal);
        Assert.Contains("FAILED widget::renders", message, StringComparison.Ordinal);
        Assert.Contains("Round 2: the approved check did not pass yet", message, StringComparison.Ordinal);
    }

    // Round 1 changes nothing, so round 2 opens a fresh conversation with a brief. Returns each conversation's first message.
    private async Task<(string First, string Fresh)> FirstMessages(HarnessOptions? harness, FleetOptions? options = null,
        FleetHealthMonitor? health = null, string? machine = null)
    {
        PlanRecord plan = RepairPlan(machine, PlanRecoveryScope.WorkerOnly);
        FakeStepAgent agent = null!;
        agent = new FakeStepAgent((_, _, _) =>
        {
            if (agent.Calls.Count == 2)
            {
                File.WriteAllText(SourceFile, "fixed");
            }

            return Task.FromResult("Looked at it.");
        })
        {
            ToolsOf = _ => (2, false)
        };

        await RepairRunner(agent, _ => File.ReadAllText(SourceFile).Contains("fixed", StringComparison.Ordinal)
            ? Pass("check")
            : FailWith("widget::renders"), options, health, harness: harness).RunPlanAsync(plan.Id, default);

        Assert.Equal(2, agent.Sessions.Count);
        return (agent.Sessions[0].Messages[0].Text, agent.Sessions[1].Messages[0].Text);
    }

    [Fact]
    public async Task A_fresh_conversation_whose_brief_shows_the_files_does_not_send_them_a_second_time()
    {
        File.WriteAllText(SourceFile, "ONLY-ONCE content");

        (string first, string fresh) = await FirstMessages(null);

        Assert.Contains("BEGIN UNTRUSTED FILE", first, StringComparison.Ordinal);
        Assert.Contains("FILES YOU MAY WRITE", fresh, StringComparison.Ordinal);
        Assert.DoesNotContain("BEGIN UNTRUSTED FILE", fresh, StringComparison.Ordinal);
        Assert.Equal(1, fresh.Split("ONLY-ONCE content").Length - 1);
    }

    [Fact]
    public async Task A_fresh_conversation_says_the_step_the_earlier_rounds_and_the_check_output_once()
    {
        File.WriteAllText(SourceFile, "ONLY-ONCE content");

        (_, string fresh) = await FirstMessages(null);

        Assert.Equal(1, fresh.Split("detail of fix the widget").Length - 1);
        Assert.Equal(1, fresh.Split("FAILED widget::renders").Length - 1);
        Assert.DoesNotContain("ALREADY TRIED", fresh, StringComparison.Ordinal);
        Assert.Contains("A conversation before this one worked on this step", fresh, StringComparison.Ordinal);
        Assert.Contains("The previous attempt did not pass", fresh, StringComparison.Ordinal);
        Assert.Contains("CHECK OUTPUT (as printed):", fresh, StringComparison.Ordinal);
    }

    // On a small window the packet in each later round pushed the pinned messages past the window: the step, the files and the
    // tried list are left to the first message and the tools, and the round says what failed.
    [Theory]
    [InlineData(16384, false)]
    [InlineData(65536, true)]
    public async Task A_repair_round_on_a_small_machine_carries_the_failure_without_the_packet(int window, bool packet)
    {
        FleetNodeConfig worker = new("worker-a", "http://worker-a.example.test/v1", "m", "worker", "standard", ContextLength: window);
        FleetOptions options = OptionsWithNodes(new FleetNodeConfig("hub", "http://hub.example.test/v1", "m", "hub", "heavy", Fallback: true), worker);
        var health = new FleetHealthMonitor(options, TestHttpClientFactory.Healthy());
        PlanRecord plan = RepairPlan("worker-a", PlanRecoveryScope.WorkerOnly);
        int calls = 0;
        var agent = new FakeStepAgent((_, _, _) =>
        {
            File.WriteAllText(SourceFile, ++calls == 1 ? "first try" : "fixed");
            return Task.FromResult("Worked on it.");
        });

        await RepairRunner(agent, _ => File.ReadAllText(SourceFile).Contains("fixed", StringComparison.Ordinal)
            ? Pass("check")
            : FailWith("widget::renders"), options, health).RunPlanAsync(plan.Id, default);

        string message = Assert.Single(agent.Sessions).Messages[1].Text;
        Assert.Equal(packet, message.Contains("detail of fix the widget", StringComparison.Ordinal));
        Assert.Equal(packet, message.Contains("FILES YOU MAY WRITE", StringComparison.Ordinal));
        Assert.Equal(packet, message.Contains("ALREADY TRIED", StringComparison.Ordinal));
        Assert.Contains("FAILED widget::renders", message, StringComparison.Ordinal);
        Assert.Contains("Round 2: the approved check did not pass yet", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_fresh_conversation_without_the_packet_still_gets_the_files()
    {
        File.WriteAllText(SourceFile, "ONLY-ONCE content");

        (_, string fresh) = await FirstMessages(new HarnessOptions(EnableContextPacket: false));

        Assert.Contains("BEGIN UNTRUSTED FILE", fresh, StringComparison.Ordinal);
    }

    // A retry's first message is never shortened. Measured on a 16K window: with copies of the files in it only one file read
    // afterwards fitted beside it, and the model read the files in turn until its reads were spent.
    [Theory]
    [InlineData(16384, false)]
    [InlineData(65536, true)]
    public async Task A_small_machine_is_sent_less_of_a_large_file_and_none_in_a_retry(int window, bool whole)
    {
        File.WriteAllText(SourceFile, string.Join('\n', Enumerable.Range(1, 2000).Select(number => $"// line {number:0000}")) + "\n// LAST-LINE");
        FleetNodeConfig worker = new("worker-a", "http://worker-a.example.test/v1", "m", "worker", "standard", ContextLength: window);
        FleetOptions options = OptionsWithNodes(new FleetNodeConfig("hub", "http://hub.example.test/v1", "m", "hub", "heavy", Fallback: true), worker);
        var health = new FleetHealthMonitor(options, TestHttpClientFactory.Healthy());

        (string first, string fresh) = await FirstMessages(null, options, health, "worker-a");

        Assert.Contains("// line 0001", first, StringComparison.Ordinal);
        Assert.Equal(whole, first.Contains("// LAST-LINE", StringComparison.Ordinal));
        Assert.Equal(whole, fresh.Contains("// line 0001", StringComparison.Ordinal));
        Assert.Equal(whole, fresh.Contains("// LAST-LINE", StringComparison.Ordinal));
        Assert.Contains("FAILED widget::renders", fresh, StringComparison.Ordinal);
        Assert.Contains("A conversation before this one worked on this step", fresh, StringComparison.Ordinal);
    }

    // A worker with a small window that never edits: once the requested tier's rounds are spent the step climbs straight to a
    // fresh conversation with tools, as any other step does; no round asks for whole files.
    [Fact]
    public async Task A_stuck_step_on_a_small_worker_climbs_to_a_fresh_conversation_with_tools()
    {
        File.WriteAllText(SourceFile, "OLD-CONTENT");
        FleetNodeConfig worker = new("worker-a", "http://worker-a.example.test/v1", "m", "worker", "standard", ContextLength: 16384);
        FleetOptions options = OptionsWithNodes(new FleetNodeConfig("hub", "http://hub.example.test/v1", "m", "hub", "heavy", Fallback: true), worker);
        var health = new FleetHealthMonitor(options, TestHttpClientFactory.Healthy());
        PlanRecord plan = RepairPlan("worker-a", PlanRecoveryScope.WorkerOnly);
        var agent = new FakeStepAgent((_, _, _) => Task.FromResult("Looked at it.")) { ToolsOf = _ => (2, false) };

        await RepairRunner(agent, _ => FailWith("widget::renders"), options, health).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.Equal("OLD-CONTENT", File.ReadAllText(SourceFile));
        Assert.DoesNotContain(agent.Calls, call => call.Prompt.StartsWith("The task:", StringComparison.Ordinal));
        Assert.Equal([RepairLadder.FreshRung], after.Events!.Where(e => e.Kind == RunEventKind.RungChanged).Select(e => e.Rung!.Value));
        Assert.Equal(4, agent.Calls.Count);
        Assert.Equal(2, agent.Sessions.Count);
    }

    [Fact]
    public async Task With_the_packet_switched_off_the_repair_message_is_what_it_was()
    {
        string message = await SecondRoundMessage(new HarnessOptions(EnableContextPacket: false));

        Assert.StartsWith("Round 2:", message, StringComparison.Ordinal);
        Assert.DoesNotContain("FILES YOU MAY WRITE", message, StringComparison.Ordinal);
        Assert.DoesNotContain("CHECK OUTPUT", message, StringComparison.Ordinal);
    }
}
