namespace AgentFleet.Tests;

/// <summary>
/// The review of new tests before they are fixed: a model that did not write them looks for tests that contradict each other, since
/// no code can ever pass those. The hub's model reads them when it writes the heavy steps, also in Conservative mode.
/// </summary>
public sealed class PlanRunnerTestsTestFirstReview : PlanRunnerTestBase
{
    private const string Contradiction = "MISSING | the default currency is demanded twice with different values | \"USD\" in the first test, \"$\" in the third\nRESULT: FAIL";
    private const string Agreement = "OK | the tests agree with each other and with the step's text | 6\nRESULT: PASS";

    private sealed record Outcome(PlanRecord Plan, FakeStepAgent Agent)
    {
        public IEnumerable<string> Reviews => Plan.Events!.Where(runEvent => runEvent.Kind == RunEventKind.StepReview).Select(runEvent => runEvent.FailureClass).OfType<string>();

        public PlanRunEvent LastReview => Plan.Events!.Last(runEvent => runEvent.Kind == RunEventKind.StepReview);
    }

    // Runs one tests step, written by a worker, whose reviews give these answers in turn; the last one is given again after that.
    private async Task<Outcome> RunAsync(string[] answers, string review = PlanSecondOpinion.Auto, bool heavyStepsOnHub = true)
    {
        string project = NewGitProject();
        Outcome? outcome = null;
        await ScratchProject.RunAsync(project, async () =>
        {
            FleetOptions options = OptionsWithNodes(
                new FleetNodeConfig("big", "http://big.example.test/v1", "m", "hub", "heavy", Fallback: true),
                new FleetNodeConfig("worker-a", "http://worker.example.test/v1", "m", "worker", "standard",
                    Workspace: new FleetWorkerWorkspaceConfig("worker.example.test", "worker", "C:/fleet-test/worker-key.pem",
                        "SHA256:synthetic-host-key", "/tmp/fleet-test/workspaces", "linux")));
            var health = new FleetHealthMonitor(options, TestHttpClientFactory.Healthy());
            PlanRecord plan = NewPlan(TestsStep());
            Store.Update(plan.Id, current => current with { WorkingDirectory = project });
            Store.SelectMachine(plan.Id, 1, "worker-a", out _);
            Store.Approve(plan.Id, recoveryScope: PlanRecoveryScope.AllowHubRescue, autoRetries: 0, review: review);

            int round = 0, asked = 0;
            var agent = new FakeStepAgent((_, _, _) =>
            {
                WriteProjectFile(project, "tests/LimitTests.cs", $"tests, round {++round}\n");
                return Task.FromResult("Done.");
            })
            {
                Auditor = _ => new StepAgentReply(answers[Math.Min(asked++, answers.Length - 1)], 0, false)
            };
            await new PlanRunnerBuilder(Store).WithAgent(new WriterAgent(agent)).WithGitAwareChecks(_ => TestsFailOutput)
                .OnWorker(options, health, new FakeWorkerWorkspaceManager(NothingToRecover)).WithoutDelays().WithRoundsPerRung(4)
                .WithTestFirst(TestFirstMode.On).WithTestWriterNode(() => "model").WithModeService(ModeService(FleetMode.Conservative))
                .WithHeavyStepsOnHub(heavyStepsOnHub).Build().RunPlanAsync(plan.Id, default);
            outcome = new Outcome(Store.Get(plan.Id)!, agent);
        });
        return outcome!;
    }

    [Fact]
    public async Task Tests_that_contradict_each_other_go_back_to_their_writer_before_they_are_fixed()
    {
        Outcome run = await RunAsync([Contradiction, Agreement]);

        Assert.Equal(StepStatus.Done, run.Plan.Steps[0].Status);
        Assert.Equal(["Failed", "Passed"], run.Reviews);
        Assert.Equal(2, run.Agent.Calls.Count);
        Assert.Contains("the default currency is demanded twice", run.Agent.Calls[1].Prompt, StringComparison.Ordinal);
        Assert.Contains("The tests must still fail while the feature is missing", run.Agent.Calls[1].Prompt, StringComparison.Ordinal);
        Assert.Single(run.Plan.Events!, runEvent => runEvent.Kind == RunEventKind.FrozenTests);
    }

    [Fact]
    public async Task The_hub_reads_the_tests_in_conservative_mode_when_it_writes_the_heavy_steps()
    {
        Outcome run = await RunAsync([Agreement]);

        FakeAuditCall review = Assert.Single(run.Agent.Audits);
        Assert.Equal("big", review.Machine);
        Assert.Contains("two lines demand different values for the same thing", review.Message, StringComparison.Ordinal);
        Assert.Contains("makes up data which existing code of the project sends or saves", review.Message, StringComparison.Ordinal);
        Assert.Contains("tests, round 1", review.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Conservative", run.LastReview.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_heavy_steps_on_the_hub_no_other_machine_reads_the_tests_and_they_are_accepted()
    {
        Outcome run = await RunAsync([Contradiction], heavyStepsOnHub: false);

        Assert.Equal(StepStatus.Done, run.Plan.Steps[0].Status);
        Assert.Empty(run.Agent.Audits);
        Assert.Equal(["Skipped"], run.Reviews);
    }

    [Fact]
    public async Task A_reviewer_that_is_never_content_does_not_hold_the_tests_up_for_ever()
    {
        Outcome run = await RunAsync([Contradiction]);

        Assert.Equal(StepStatus.Done, run.Plan.Steps[0].Status);
        Assert.Equal(["Failed", "Failed", "Skipped"], run.Reviews);
        Assert.Contains("sent back twice", run.LastReview.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_answer_that_cannot_be_used_is_asked_for_once_more_in_the_words_of_this_review()
    {
        Outcome run = await RunAsync(["I would have to look at the files first.", Agreement]);

        Assert.Equal(["Passed"], run.Reviews);
        Assert.Equal(TestsReview.AskForTheList, run.Agent.Audits[1].Message);
    }

    [Fact]
    public async Task Tests_are_not_read_when_the_plan_asks_for_no_review()
    {
        Outcome run = await RunAsync([Contradiction], review: PlanSecondOpinion.Off);

        Assert.Equal(StepStatus.Done, run.Plan.Steps[0].Status);
        Assert.Empty(run.Reviews);
    }
}
