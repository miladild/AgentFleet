namespace AgentFleet.Tests;

public sealed partial class PlanRunnerTestsOwnTest : PlanRunnerTestBase
{
    [Fact]
    public async Task A_ruler_reply_with_no_verdict_is_kept_in_the_log_well_past_the_first_few_hundred_characters()
    {
        // Measured: the log kept the first 300 characters of such a reply, so nobody could tell whether a verdict was in it.
        string project = NewGitProject();
        await RunThenDeleteTreeAsync(project, async () =>
        {
            var setup = DisputePlan(project, StepWithItsOwnTest());
            var workspaces = CleanWorkspaces();
            string reply = "Let me analyze this carefully. " + new string('a', 2000) + " TAIL-MARKER " + new string('b', 6000);
            var budget = new RulingBudget(4, _ => new StepAgentReply(reply, 0, false));
            var fake = WritesItsOwnTest(project, budget);
            int checks = 0;
            await OwnTestRunner(new RulingAgent(fake), workspaces, setup.Options, setup.Health,
                    command => command != "dotnet test" ? BuildPassOutput : ++checks < 4 ? TestsFailOutput : TestsPassOutput, roundsPerRung: 3)
                .RunPlanAsync(setup.Plan.Id, default).WaitAsync(DisputeTimeLimit);

            PlanRunEvent ruling = Store.Get(setup.Plan.Id)!.Events!.First(e => e.Kind == RunEventKind.TestRuling);
            Assert.Equal("NoVerdict", ruling.FailureClass);
            Assert.Contains("TAIL-MARKER", ruling.Detail, StringComparison.Ordinal);
            Assert.DoesNotContain(new string('b', 6000), ruling.Detail, StringComparison.Ordinal);
            Assert.True(ruling.Detail.Length <= FleetPlanStore.MaxRulingDetailCharacters + 3);
        });
    }

    [Fact]
    public async Task A_ruler_reply_with_no_verdict_is_asked_once_more_for_the_verdict_alone_in_the_same_conversation()
    {
        // Measured: a ruler that writes its analysis first ignored "verdict first" in three of three rulings, and each took minutes.
        string project = NewGitProject();
        await RunThenDeleteTreeAsync(project, async () =>
        {
            var setup = DisputePlan(project, StepWithItsOwnTest());
            var workspaces = CleanWorkspaces();
            var budget = new RulingBudget(2, call => call.Number == 1
                ? new StepAgentReply("Let me analyze this carefully. The test is right and the code refuses nothing.", 0, false)
                : new StepAgentReply(CodeWrongRuling, 0, false));
            var fake = WritesItsOwnTest(project, budget);
            int checks = 0;
            await OwnTestRunner(new RulingAgent(fake), workspaces, setup.Options, setup.Health,
                    command => command != "dotnet test" ? BuildPassOutput : ++checks < 4 ? TestsFailOutput : TestsPassOutput, roundsPerRung: 3)
                .RunPlanAsync(setup.Plan.Id, default).WaitAsync(DisputeTimeLimit);

            PlanRunEvent ruling = Store.Get(setup.Plan.Id)!.Events!.First(e => e.Kind == RunEventKind.TestRuling);
            Assert.Equal("CodeWrong", ruling.FailureClass);
            Assert.Equal(2, budget.Calls);
            Assert.Equal(0, budget.Violations);
            Assert.Equal(2, fake.Audits.Count);
            Assert.Equal(fake.Audits[0].Role, fake.Audits[1].Role);
            Assert.Contains("no VERDICT line", fake.Audits[1].Message, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task A_ruler_is_asked_with_a_cap_on_its_first_answer_and_a_shorter_cap_on_the_verdict_only_ask()
    {
        // Measured: a ruler on a slow machine wrote more than 3000 tokens of analysis before its verdict, which took minutes.
        string project = NewGitProject();
        await RunThenDeleteTreeAsync(project, async () =>
        {
            var setup = DisputePlan(project, StepWithItsOwnTest());
            var workspaces = CleanWorkspaces();
            var budget = new RulingBudget(2, call => call.Number == 1
                ? new StepAgentReply("Let me analyze this carefully. The test is right and the code refuses nothing.", 0, false)
                : new StepAgentReply(CodeWrongRuling, 0, false));
            var fake = WritesItsOwnTest(project, budget);
            int checks = 0;
            await OwnTestRunner(new RulingAgent(fake), workspaces, setup.Options, setup.Health,
                    command => command != "dotnet test" ? BuildPassOutput : ++checks < 4 ? TestsFailOutput : TestsPassOutput, roundsPerRung: 3)
                .RunPlanAsync(setup.Plan.Id, default).WaitAsync(DisputeTimeLimit);

            Assert.Equal(2, fake.Audits.Count);
            Assert.Equal(1500, fake.Audits[0].MaxOutputTokens);
            Assert.Equal(400, fake.Audits[1].MaxOutputTokens);
        });
    }

    [Fact]
    public async Task A_ruler_that_gives_no_verdict_twice_is_logged_with_both_replies_and_asked_no_third_time()
    {
        string project = NewGitProject();
        await RunThenDeleteTreeAsync(project, async () =>
        {
            var setup = DisputePlan(project, StepWithItsOwnTest());
            var workspaces = CleanWorkspaces();
            var budget = new RulingBudget(4, call => new StepAgentReply(call.Number == 1 ? "FIRST-REPLY analysis only." : "SECOND-REPLY analysis only.", 0, false));
            var fake = WritesItsOwnTest(project, budget);
            int checks = 0;
            await OwnTestRunner(new RulingAgent(fake), workspaces, setup.Options, setup.Health,
                    command => command != "dotnet test" ? BuildPassOutput : ++checks < 4 ? TestsFailOutput : TestsPassOutput, roundsPerRung: 3)
                .RunPlanAsync(setup.Plan.Id, default).WaitAsync(DisputeTimeLimit);

            PlanRunEvent ruling = Store.Get(setup.Plan.Id)!.Events!.First(e => e.Kind == RunEventKind.TestRuling);
            Assert.Equal("NoVerdict", ruling.FailureClass);
            Assert.Contains("FIRST-REPLY", ruling.Detail, StringComparison.Ordinal);
            Assert.Contains("SECOND-REPLY", ruling.Detail, StringComparison.Ordinal);
            Assert.Equal(0, budget.Violations);
            Assert.All(fake.Audits.GroupBy(call => call.Role), group => Assert.True(group.Count() <= 4));
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Every_ruler_ask_writes_how_long_it_took_and_how_long_each_reply_was(bool giveVerdict)
    {
        // Measured: rulings took 49 of 131 minutes in a live run, three of seven returned nothing after eight minutes, and the log
        // held neither a duration nor a reply size, so the cause could not be read.
        string project = NewGitProject();
        await RunThenDeleteTreeAsync(project, async () =>
        {
            var setup = DisputePlan(project, StepWithItsOwnTest());
            var workspaces = CleanWorkspaces();
            var budget = new RulingBudget(4, call => giveVerdict && call.Number == 1
                ? new StepAgentReply(CodeWrongRuling, 0, false)
                : new StepAgentReply("Analysis only, " + new string('x', 400), 0, false));
            var fake = WritesItsOwnTest(project, budget);
            int checks = 0;
            await OwnTestRunner(new RulingAgent(fake), workspaces, setup.Options, setup.Health,
                    command => command != "dotnet test" ? BuildPassOutput : ++checks < 4 ? TestsFailOutput : TestsPassOutput, roundsPerRung: 3)
                .RunPlanAsync(setup.Plan.Id, default).WaitAsync(DisputeTimeLimit);

            PlanRunEvent timing = Store.Get(setup.Plan.Id)!.Events!.First(e => e.Kind == TestRulingCoordinator.RulerTimingEvent);
            Assert.Contains("answered after", timing.Detail, StringComparison.Ordinal);
            Assert.Contains(giveVerdict ? $"{CodeWrongRuling.Length} characters" : "415 characters", timing.Detail, StringComparison.Ordinal);
            if (!giveVerdict)
            {
                Assert.Contains("asked again for the verdict alone", timing.Detail, StringComparison.Ordinal);
            }
        });
    }

    [Fact]
    public async Task A_long_ruler_reply_with_no_verdict_keeps_its_end_in_the_log_as_well_as_its_start()
    {
        string project = NewGitProject();
        await RunThenDeleteTreeAsync(project, async () =>
        {
            var setup = DisputePlan(project, StepWithItsOwnTest());
            var workspaces = CleanWorkspaces();
            string reply = "START-MARKER " + new string('a', 9000) + " END-MARKER";
            var budget = new RulingBudget(4, _ => new StepAgentReply(reply, 0, false));
            var fake = WritesItsOwnTest(project, budget);
            int checks = 0;
            await OwnTestRunner(new RulingAgent(fake), workspaces, setup.Options, setup.Health,
                    command => command != "dotnet test" ? BuildPassOutput : ++checks < 4 ? TestsFailOutput : TestsPassOutput, roundsPerRung: 3)
                .RunPlanAsync(setup.Plan.Id, default).WaitAsync(DisputeTimeLimit);

            PlanRunEvent ruling = Store.Get(setup.Plan.Id)!.Events!.First(e => e.Kind == RunEventKind.TestRuling);
            Assert.Contains("START-MARKER", ruling.Detail, StringComparison.Ordinal);
            Assert.Contains("END-MARKER", ruling.Detail, StringComparison.Ordinal);
            Assert.True(ruling.Detail.Length <= FleetPlanStore.MaxRulingDetailCharacters + 3);
        });
    }
}
