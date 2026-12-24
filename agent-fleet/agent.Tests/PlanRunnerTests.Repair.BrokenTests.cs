namespace AgentFleet.Tests;

// A round that makes new tests pass and breaks old ones: it is not kept as the best round, and the model is told which tests it broke.
public sealed partial class PlanRunnerTestsRepair
{
    private const string BrokenNote = "These tests passed before your change and failed after it, so the change was undone:\n- an unchanged price does not flash\n- board has an Add button\n";

    private static string BoardRun(string[] passing, string[] failing) =>
        "Exit code: 1\n--- stdout ---\n" + string.Concat(passing.Select(name => $"✔ {name} (1ms)\n")) +
        string.Concat(failing.Select(name => $"✖ {name} (1ms)\n")) + $"ℹ tests {passing.Length + failing.Length}\nℹ fail {failing.Length}\n";

    private static string BoardChecks(string content) => content switch
    {
        "fixed" => Pass("check"),
        "traded" => BoardRun(["label one", "label two", "label three"], ["an unchanged price does not flash", "board has an Add button"]),
        _ => BoardRun(["an unchanged price does not flash", "board has an Add button"], ["label one", "label two", "label three"])
    };

    [Fact]
    public async Task A_round_that_trades_new_failures_for_broken_old_tests_is_undone_and_names_them_first()
    {
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();
        PlanRecord plan = RepairPlan("worker-a", PlanRecoveryScope.WorkerOnly);
        string[] writes = ["start", "traded", "fixed"];
        int calls = 0;
        var agent = new FakeStepAgent((_, _, _) =>
        {
            File.WriteAllText(SourceFile, writes[Math.Min(calls++, writes.Length - 1)]);
            return Task.FromResult("Done.");
        });

        await RepairRunner(agent, _ => BoardChecks(File.ReadAllText(SourceFile)), options, health).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        PlanRunEvent traded = after.Events!.Where(runEvent => runEvent.Kind == RunEventKind.RoundClassified).ElementAt(1);
        Assert.Equal(nameof(FailureClass.Regression), traded.FailureClass);
        Assert.Equal(2, traded.BrokenTests);
        PlanRunEvent undone = Assert.Single(after.Events!, runEvent => runEvent.Kind == RunEventKind.RoundRolledBack);
        Assert.Contains("left 2 failing, 2 of them passed before where round 1 had 3 failing", undone.Detail);
        string message = Assert.Single(agent.Sessions).Messages[2].Text;
        int note = message.IndexOf(BrokenNote, StringComparison.Ordinal);
        Assert.True(note >= 0, message);
        Assert.True(note < message.IndexOf("✖ label one", StringComparison.Ordinal), "the broken tests are named before the check's output");
    }
}
