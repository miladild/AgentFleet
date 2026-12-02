namespace AgentFleet.Tests;

public sealed partial class PlanRunnerTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_step_whose_check_failed_twice_is_offered_web_lookup_from_its_next_round(bool enabled)
    {
        string project = NewGitProject();
        await RunThenDeleteTreeAsync(project, async () =>
        {
            var setup = DisputePlan(project, StepWithItsOwnTest());
            var workspaces = CleanWorkspaces();
            var fake = WritesItsOwnTest(project, new RulingBudget(0, _ => new StepAgentReply("", 0, false)));
            await OwnTestRunner(new RulingAgent(fake), workspaces, setup.Options, setup.Health,
                    command => command != "dotnet test" ? BuildPassOutput : TestsFailOutput,
                    harness: new HarnessOptions(EnableArbiter: false, EnableWebLookup: enabled), roundsPerRung: 3)
                .RunPlanAsync(setup.Plan.Id, default).WaitAsync(DisputeTimeLimit);

            Assert.True(fake.Calls.Count >= 3, $"only {fake.Calls.Count} rounds ran");
            Assert.All(fake.Calls.Take(2), call => Assert.DoesNotContain(ModelAttemptRunner.WebLookupNote, call.Prompt));
            if (enabled)
                Assert.All(fake.Calls.Skip(2), call => Assert.Contains(ModelAttemptRunner.WebLookupNote, call.Prompt));
            else
                Assert.All(fake.Calls, call => Assert.DoesNotContain(ModelAttemptRunner.WebLookupNote, call.Prompt));
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_first_offer_of_web_lookup_in_an_attempt_is_written_to_the_run_log_once(bool enabled)
    {
        // Measured: a stuck step's model never used the web tools, and the log could not say whether they were ever offered.
        string project = NewGitProject();
        await RunThenDeleteTreeAsync(project, async () =>
        {
            var setup = DisputePlan(project, StepWithItsOwnTest());
            var workspaces = CleanWorkspaces();
            var fake = WritesItsOwnTest(project, new RulingBudget(0, _ => new StepAgentReply("", 0, false)));
            await OwnTestRunner(new RulingAgent(fake), workspaces, setup.Options, setup.Health,
                    command => command != "dotnet test" ? BuildPassOutput : TestsFailOutput,
                    harness: new HarnessOptions(EnableArbiter: false, EnableWebLookup: enabled), roundsPerRung: 3)
                .RunPlanAsync(setup.Plan.Id, default).WaitAsync(DisputeTimeLimit);

            IReadOnlyList<PlanRunEvent> events = Store.Get(setup.Plan.Id)!.Events!;
            PlanRunEvent[] offered = events.Where(e => e.Kind == ModelAttemptRunner.WebLookupOfferedEvent).ToArray();
            if (!enabled)
            {
                Assert.Empty(offered);
                return;
            }

            Assert.NotEmpty(offered);
            Assert.Equal(offered.Length, offered.Select(e => e.Attempt).Distinct().Count());
            Assert.True(events.TakeWhile(e => e != offered[0]).Count(e => e.Kind is RunEventKind.CheckFailed or RunEventKind.FinalValidationFailed) >= 2);
        });
    }
}
