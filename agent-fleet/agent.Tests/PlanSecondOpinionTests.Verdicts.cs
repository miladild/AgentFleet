using static AgentFleet.Tests.TestDoubles;

namespace AgentFleet.Tests;

public sealed partial class PlanSecondOpinionTests : PlanTestBase
{
    [Fact]
    public async Task A_step_whose_check_passes_is_read_by_the_hub_and_accepted_on_PASS()
    {
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();
        PlanRecord plan = CreateOneStepPlan("test.txt", PlanRecoveryScope.AllowHubRescue);
        ApproveForReview(plan, PlanRecoveryScope.AllowHubRescue);

        int call = 0;
        var agent = new FakeStepAgent((_, _, _) =>
        {
            File.WriteAllText(Path.Combine(ProjectDirectory, "test.txt"), $"version {++call}");
            return Task.FromResult("Done.");
        })
        {
            Auditor = _ => new StepAgentReply("PASS\nThe rule and its test agree.", 0, false)
        };

        await RepairRunner(agent, _ => Pass("check"), options, health).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal(StepStatus.Done, after.Steps[0].Status);

        // Exactly one audit call
        FakeAuditCall[] audits = agent.Audits.Where(a => a.Role == PlanRunnerToolPolicy.StepReviewRole).ToArray();
        Assert.Single(audits);
        FakeAuditCall audit = audits[0];
        Assert.Equal("step-review", audit.Role);
        Assert.Equal("hub", audit.Machine);
        Assert.Equal("heavy", audit.Tier);
        Assert.Contains("review me", audit.Message);
        Assert.Contains("FAIL", audit.Message);
        Assert.Contains("version 1", audit.Message);

        // StepReview event with FailureClass "Passed"
        PlanRunEvent[] reviews = after.Events!.Where(e => e.Kind == RunEventKind.StepReview && e.FailureClass == "Passed").ToArray();
        Assert.Single(reviews);
        Assert.Contains("Reviewed by hub", reviews[0].Detail);
        PlanRunEvent stepDone = Assert.Single(after.Events!, e => e.Kind == RunEventKind.StepDone);
        Assert.Contains("Evidence: own check and a second opinion agreed.", stepDone.Detail);
        Assert.Equal(PlanEvidence.SecondOpinionAgreed, after.Steps[0].Evidence);
        Assert.Equal(PlanEvidence.SecondOpinionAgreed, after.Evidence);
        PlanRunEvent planDone = Assert.Single(after.Events!, e => e.Kind == RunEventKind.PlanDone);
        Assert.Equal("Every step passed its check. Independent review: 1 of 1 steps.", planDone.Detail);
    }

    [Fact]
    public async Task A_FAIL_goes_back_to_the_model_as_a_failed_round_and_the_next_pass_is_accepted()
    {
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();
        PlanRecord plan = CreateOneStepPlan("test.txt", PlanRecoveryScope.AllowHubRescue);
        ApproveForReview(plan, PlanRecoveryScope.AllowHubRescue);

        int call = 0;

        // Each review is a conversation of its own, so the answer is chosen by how many reviews there have been.
        int reviews = 0;
        var agent = new FakeStepAgent((_, _, _) =>
        {
            File.WriteAllText(Path.Combine(ProjectDirectory, "test.txt"), $"version {++call}");
            return Task.FromResult("Worked on it.");
        })
        {
            Auditor = _ => ++reviews == 1
                ? new StepAgentReply("FAIL\n1. src.cs: the July 3 rule is wrong", 0, false)
                : new StepAgentReply("PASS\nNow the rule and its test agree.", 0, false)
        };

        await RepairRunner(agent, _ => Pass("check"), options, health).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal(2, agent.Audits.Count(a => a.Role == PlanRunnerToolPolicy.StepReviewRole));

        // The step's model is told, in the same conversation, why its passing check was not enough.
        FakeStepSession session = Assert.Single(agent.Sessions);
        Assert.Equal(2, session.Messages.Count);
        Assert.Contains("Not accepted: a reviewer", session.Messages[1].Text);
        Assert.Contains("the July 3 rule is wrong", session.Messages[1].Text);

        Assert.Equal(new[] { "Failed", "Passed" },
            after.Events!.Where(e => e.Kind == RunEventKind.StepReview).Select(e => e.FailureClass).ToArray());
    }

    [Fact]
    public async Task Work_whose_check_passed_is_put_back_when_the_round_after_the_review_breaks_the_check()
    {
        // Round 1 passes its check and only the reviewer sends it back. Round 2 then breaks the check: round 3 starts from round 1's
        // file, with the reviewer's findings in front of it, and not from the broken one.
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();
        PlanRecord plan = CreateOneStepPlan("test.txt", PlanRecoveryScope.AllowHubRescue);
        ApproveForReview(plan, PlanRecoveryScope.AllowHubRescue);
        string file = Path.Combine(ProjectDirectory, "test.txt");
        var seenAtStart = new List<string>();
        int reviews = 0;
        var agent = new FakeStepAgent((_, _, _) =>
        {
            seenAtStart.Add(File.ReadAllText(file));
            return WriteTestFile(seenAtStart.Count switch { 1 => "green", 2 => "broken", _ => "finished" });
        })
        {
            Auditor = _ => ++reviews == 1
                ? new StepAgentReply("FAIL\n1. src.cs: the July 3 rule is wrong", 0, false)
                : new StepAgentReply("PASS\nNow the rule and its test agree.", 0, false)
        };

        await RepairRunner(agent, _ => File.ReadAllText(file) == "broken" ? FailWith("t1") : Pass("check"), options, health, roundsPerRung: 3)
            .RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal(["initial", "green", "green"], seenAtStart);
        PlanRunEvent undone = Assert.Single(after.Events!, e => e.Kind == RunEventKind.RoundRolledBack);
        Assert.Contains("where round 1 had a passing check", undone.Detail);
        Assert.Contains("the July 3 rule is wrong", Assert.Single(agent.Sessions).Messages[2].Text);
    }

    [Fact]
    public async Task A_reviewer_that_keeps_rejecting_parks_the_step_with_cause_review()
    {
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();
        PlanRecord plan = CreateOneStepPlan("test.txt", PlanRecoveryScope.AllowHubRescue);
        ApproveForReview(plan, PlanRecoveryScope.AllowHubRescue);

        var agent = ReviewedAgent("version X", _ => new StepAgentReply("FAIL\nStill not right.", 0, false));

        await RepairRunner(agent, _ => Pass("check"), options, health).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.NotEqual(PlanStatus.Done, after.Status);
        Assert.Equal(StepStatus.Parked, after.Steps[0].Status);
        Assert.Null(after.Steps[0].Evidence);
        Assert.Null(after.Evidence);

        // StepParked event with FailureSignature "review"
        PlanRunEvent? parked = after.Events?.FirstOrDefault(e => e.Kind == RunEventKind.StepParked);
        Assert.NotNull(parked);
        Assert.Equal("review", parked.FailureSignature);
    }

    [Fact]
    public async Task A_reviewer_that_cannot_be_reached_never_blocks_the_step()
    {
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();
        PlanRecord plan = CreateOneStepPlan("test.txt", PlanRecoveryScope.AllowHubRescue);
        ApproveForReview(plan, PlanRecoveryScope.AllowHubRescue);

        var agent = ReviewedAgent("version 1", _ => throw new HttpRequestException("down"));

        await RepairRunner(agent, _ => Pass("check"), options, health).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);

        // StepReview event with FailureClass "Unavailable"
        PlanRunEvent? review = after.Events?.FirstOrDefault(e => e.Kind == RunEventKind.StepReview && e.FailureClass == "Unavailable");
        Assert.NotNull(review);
    }

    [Fact]
    public async Task A_reviewer_that_gives_no_verdict_never_blocks_the_step()
    {
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();
        PlanRecord plan = CreateOneStepPlan("test.txt", PlanRecoveryScope.AllowHubRescue);
        ApproveForReview(plan, PlanRecoveryScope.AllowHubRescue);

        var agent = ReviewedAgent("version 1", _ => new StepAgentReply("I think it is fine", 0, false));

        await RepairRunner(agent, _ => Pass("check"), options, health).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);

        // StepReview event with FailureClass "NoVerdict"
        PlanRunEvent? review = after.Events?.FirstOrDefault(e => e.Kind == RunEventKind.StepReview && e.FailureClass == "NoVerdict");
        Assert.NotNull(review);
    }

    [Fact]
    public async Task A_FAIL_that_does_not_say_what_is_missing_is_asked_for_the_list_once_and_the_list_goes_back_to_the_model()
    {
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();
        PlanRecord plan = CreateOneStepPlan("test.txt", PlanRecoveryScope.AllowHubRescue);
        ApproveForReview(plan, PlanRecoveryScope.AllowHubRescue);
        string[] answers = ["RESULT: FAIL", "MISSING | opens on Enter | board.js: nothing listens\nRESULT: FAIL", "OK | opens on Enter | board.js: onkeydown\nRESULT: PASS"];
        int asked = 0;
        var agent = new FakeStepAgent((_, _, _) => WriteTestFile(Guid.NewGuid().ToString()))
        {
            Auditor = _ => new StepAgentReply(answers[asked++], 0, false)
        };

        await RepairRunner(agent, _ => Pass("check"), options, health).RunPlanAsync(plan.Id, default);

        Assert.Equal(PlanStatus.Done, Store.Get(plan.Id)!.Status);
        Assert.Equal(3, agent.Audits.Count);
        Assert.Equal(StepReview.AskForTheList, agent.Audits[1].Message);
        Assert.Contains(agent.Calls, call => call.Prompt.Contains("opens on Enter", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_FAIL_that_never_says_what_is_missing_does_not_send_the_step_back()
    {
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();
        PlanRecord plan = CreateOneStepPlan("test.txt", PlanRecoveryScope.AllowHubRescue);
        ApproveForReview(plan, PlanRecoveryScope.AllowHubRescue);
        var agent = ReviewedAgent("version 1", _ => new StepAgentReply("RESULT: FAIL", 0, false));

        await RepairRunner(agent, _ => Pass("check"), options, health).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal(2, agent.Audits.Count);
        Assert.Contains(after.Events!, e => e.Kind == RunEventKind.StepReview && e.FailureClass == "NoVerdict");
    }

    [Theory]
    [InlineData("PASS", "Pass")]
    [InlineData("PASS: it matches", "Pass")]
    [InlineData("FAIL\n1. a is wrong", "Fail")]
    [InlineData("**FAIL**\n1. x", "Fail")]
    [InlineData("Let me look at it.\nFAIL\n1. y", "Fail")]
    [InlineData("Passing tests are not a verdict", "None")]
    [InlineData("The code fails the example", "None")]
    [InlineData("", "None")]
    [InlineData(null, "None")]
    [InlineData("RESULT: FAIL", "Fail")]
    [InlineData("OK | saves | a.ts: save()\nRESULT: PASS", "Pass")]
    [InlineData("- **OK** | saves | a.ts: save()\n**RESULT: PASS**", "Pass")]
    [InlineData("OK | saves | a.ts: save()\nMISSING | shows an arrow | b.css: only turns the flash off\nRESULT: PASS", "Fail")]
    [InlineData("OK | saves | a.ts: save()\nMISSING | ignores data/ | .gitignore: not shown, cannot confirm\nRESULT: FAIL", "Pass")]
    [InlineData("OK | saves | a.ts: save()\nUNKNOWN | ignores data/ | .gitignore\nRESULT: PASS", "Pass")]
    [InlineData("OK | saves | a.ts: save()\nOK | the reply was cut he", "None")]
    [InlineData("UNKNOWN | saves | a.ts\nRESULT: PASS", "None")]
    public void The_verdict_is_read_from_the_list_or_the_first_line_that_starts_with_PASS_or_FAIL(string? input, string expectedKind)
    {
        ReviewVerdict verdict = StepReview.Parse(input);
        Assert.Equal(expectedKind, verdict.Kind.ToString());
    }

    [Fact]
    public void Only_the_missing_requirements_go_back_to_the_model()
    {
        ReviewVerdict verdict = StepReview.Parse("OK | saves | a.ts: save()\nMISSING | shows an arrow | b.css: none\nMISSING | fills open | c.ts: the close\nRESULT: FAIL");

        Assert.Equal("1. shows an arrow | b.css: none\n2. fills open | c.ts: the close", verdict.Text);
    }

    [Theory]
    [InlineData("Add the buttons to the panel or the page | index.html:103 (they are in a section of their own - however they do exist)")]
    [InlineData("A bad file returns 400 | app.ts:163 (the loop returns 400 at the first bad symbol - this works correctly)")]
    [InlineData("The list is saved | store.ts: save() runs after the change, so the requirement is met.")]
    public void A_finding_that_ends_by_finding_the_code_right_does_not_send_the_work_back(string line) =>
        Assert.Equal(ReviewKind.Pass, StepReview.Parse($"OK | the export | app.ts: res.json(data)\nMISSING | {line}\nRESULT: FAIL").Kind);

    [Theory]
    [InlineData("The import works | app.ts: it does not work")]
    [InlineData("The import works | app.ts: only for the first symbol it works correctly")]
    [InlineData("The import works | app.ts: the first case is handled and that works correctly, the second one is lost")]
    [InlineData("The import works | board.js: no code calls it, so the requirement is not met")]
    public void A_finding_that_ends_with_a_fault_still_sends_the_work_back(string line) =>
        Assert.Equal(ReviewKind.Fail, StepReview.Parse($"OK | the export | app.ts: res.json(data)\nMISSING | {line}\nRESULT: FAIL").Kind);

    [Fact]
    public void A_line_that_takes_itself_back_is_not_a_finding()
    {
        ReviewVerdict verdict = StepReview.Parse(
            "MISSING | loads a file the text does not name | acceptable. Not a problem per se.\nMISSING | never uses the bad settings | badStored\nRESULT: FAIL");

        Assert.Equal("1. never uses the bad settings | badStored", verdict.Text);
    }

    [Fact]
    public void The_reviewer_also_sees_the_unchanged_files_that_the_step_names()
    {
        foreach (string name in new[] { "a.ts", "b.ts", ".gitignore", ".env", "other.ts", "a.test.ts" }) File.WriteAllText(Path.Combine(ProjectDirectory, name), "text of " + name);
        PlanRecord created = CreateOneStepPlan("a.ts", PlanRecoveryScope.AllowHubRescue);
        PlanStep step = created.Steps[0] with { Files = ["b.ts", "a.ts", "gone.ts", "a.test.ts"], Detail = "Save it. Add `data/` to `.gitignore`. Keep `.env` as it is." };
        PlanRecord plan = created with { WorkingDirectory = ProjectDirectory };

        Assert.Equal(["a.ts", "b.ts", ".gitignore"], IndependentReviewers.ReadFilesToReview(plan, step, ["a.test.ts", "a.ts"]).Select(file => file.Path));
        Assert.Equal(["a.test.ts"], IndependentReviewers.ReadFilesToReview(plan, step with { Files = [], Detail = "" }, ["a.test.ts"]).Select(file => file.Path));
    }

    [Fact]
    public void A_pass_names_the_requirements_that_could_not_be_checked()
    {
        ReviewVerdict verdict = StepReview.Parse("OK | shows the price | a.ts: price\nUNKNOWN | saves the list | store.ts\nRESULT: PASS");

        Assert.Equal(ReviewKind.Pass, verdict.Kind);
        Assert.Equal("1 requirements found in the code. 1 could not be checked:\nsaves the list | store.ts", verdict.Text);
    }
}
