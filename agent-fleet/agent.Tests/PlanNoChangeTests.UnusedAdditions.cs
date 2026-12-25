using static AgentFleet.Tests.TestDoubles;

namespace AgentFleet.Tests;

/// <summary>
/// A passing step that added a function, a variable or a page id that nothing uses gets one more round, once per attempt. It is
/// accepted after that round even if the part is still unused, and the step-done note names it.
/// </summary>
public sealed class PlanNoChangeTestsUnusedAdditions : PlanNoChangeTestBase
{
    private const string Kind = "unused-additions";
    private const string Page = "<button id=\"open\">Open</button>\n";
    private const string Script = "document.getElementById(\"open\").onclick = refresh;\nfunction refresh() {}\n";

    private async Task<(PlanRecord After, FakeStepAgent Agent)> RunAsync(Action<int> work, params PlanStepInput[] steps)
    {
        WriteProjectFile("index.html", Page);
        WriteProjectFile("board.js", Script);
        PlanRecord plan = OneStepPlan(steps);
        int round = 0;
        var agent = new FakeStepAgent((_, _, _) =>
        {
            work(++round);
            return Task.FromResult("Added the panel.");
        });
        await RepairRunner(agent, _ => Pass("check")).RunPlanAsync(plan.Id, default);
        return (Store.Get(plan.Id)!, agent);
    }

    [Fact]
    public async Task A_part_that_nothing_uses_gets_one_more_round_and_then_the_step_is_done()
    {
        (PlanRecord after, FakeStepAgent agent) = await RunAsync(round =>
        {
            WriteProjectFile("index.html", Page + "<aside id=\"detail-panel\" hidden></aside>\n");
            WriteProjectFile("board.js", round == 1
                ? Script + "const detailPanel = 1;\n"
                : Script + "const detailPanel = document.getElementById(\"detail-panel\");\nrefresh(detailPanel);\n");
        }, StepListing("add a panel", "index.html", "board.js"));

        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal(2, agent.Calls.Count);
        string extra = agent.Sessions[0].Messages[1].Text;
        Assert.Contains("no code outside the tests uses: detailPanel (board.js:3), detail-panel (index.html:2). ", extra, StringComparison.Ordinal);
        // Nothing in the message may say that the check failed: it passed.
        Assert.Contains("round 1 changed board.js, index.html; the check passed, but the step was not accepted", extra, StringComparison.Ordinal);
        Assert.Contains("Round 1: the approved check `check` passes, but the step is not accepted yet. What is still to do is in the last section above.", extra, StringComparison.Ordinal);
        Assert.Contains("The check has to go on passing", extra, StringComparison.Ordinal);
        Assert.DoesNotContain("did not pass yet", extra, StringComparison.Ordinal);
        Assert.DoesNotContain("cannot make the check pass", extra, StringComparison.Ordinal);
        Assert.DoesNotContain("Where it failed", extra, StringComparison.Ordinal);
        Assert.Single(after.Events!, e => e.Kind == Kind);
        Assert.DoesNotContain(after.Events!, e => e.Kind == RunEventKind.StepDone && e.Detail.Contains("used nowhere", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_part_the_worker_keeps_is_accepted_after_the_round_and_named_in_the_note()
    {
        (PlanRecord after, FakeStepAgent agent) = await RunAsync(
            round => WriteProjectFile("board.js", Script + $"const spareTimer = {round};\n"), StepListing("add a timer", "board.js"));

        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal(2, agent.Calls.Count);
        Assert.Contains(after.Events!, e => e.Kind == RunEventKind.StepDone &&
            e.Detail.Contains("Added but used nowhere outside the tests: spareTimer (board.js:3).", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_worker_that_says_the_part_is_right_and_changes_nothing_loses_nothing()
    {
        (PlanRecord after, FakeStepAgent agent) = await RunAsync(round =>
        {
            if (round == 1) WriteProjectFile("board.js", Script + "function formatPrice() {}\n");
        }, StepListing("add a formatter for the next task", "board.js"));

        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal(2, agent.Calls.Count);
        Assert.Single(agent.Sessions);
        Assert.DoesNotContain(after.Events!, e => e.Kind is RunEventKind.StepRetried or RunEventKind.RoundRolledBack);
    }

    [Fact]
    public async Task A_part_that_a_later_step_may_use_costs_no_round()
    {
        (PlanRecord after, FakeStepAgent agent) = await RunAsync(round =>
                WriteProjectFile(round == 1 ? "board.js" : "app.js", round == 1 ? Script + "function openPanel() {}\n" : "openPanel();\n"),
            StepListing("add the panel", "board.js"), StepListing("open the panel", "app.js"));

        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal(2, agent.Calls.Count);
        Assert.DoesNotContain(after.Events!, e => e.Kind == Kind);
    }
}
