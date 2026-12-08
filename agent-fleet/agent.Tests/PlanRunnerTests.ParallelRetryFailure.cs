namespace AgentFleet.Tests;

/// <summary>
/// A parallel group whose step failed (or got a new failure line) while the run went on. The group's first attempts start from
/// what the run log says went wrong, read when the group starts, not from a copy taken before the failure was logged.
/// </summary>
public sealed partial class PlanRunnerTestsParallel : PlanRunnerTestBase
{
    [Fact]
    public async Task A_parallel_group_first_attempt_starts_from_a_failure_logged_during_the_run()
    {
        FleetNodeConfig hub = new("hub", "http://hub.example.test/v1", "m", "hub", "heavy", Fallback: true);
        FleetOptions options = OptionsWithNodes(hub,
            WorkerNodes.Worker(),
            new FleetNodeConfig("worker-b", "http://worker-b.example.test/v1", "m", "worker", "light"));
        var health = new FleetHealthMonitor(options, TestHttpClientFactory.Healthy());
        PlanRecord plan = Store.Approve(Store.Create(TestPlans.Draft("Group", "Two at once", ProjectDirectory,
        [
            new PlanStepInput("write the first file", "detail", ["one.txt"], "check one", "standard"),
            new PlanStepInput("write the second file", "detail", ["two.txt"], "check two", "light", ParallelGroup: "pair"),
            new PlanStepInput("write the third file", "detail", ["three.txt"], "check three", "standard", ParallelGroup: "pair"),
            new PlanStepInput("validate everything", "detail", ["a.cs"], "check all", "standard")
        ])).Id, recoveryScope: PlanRecoveryScope.WorkerOnly, autoRetries: 0)!;
        const string logged = "Exit code: 3 from the earlier attempt of step two: marker LOGGED-DURING-RUN";
        bool logWritten = false;
        var agent = new FakeStepAgent((prompt, _, _) =>
        {
            string name = prompt.Contains("write the first file", StringComparison.Ordinal) ? "one.txt"
                : prompt.Contains("write the second file", StringComparison.Ordinal) ? "two.txt"
                : prompt.Contains("write the third file", StringComparison.Ordinal) ? "three.txt" : "a.cs";
            if (name == "one.txt" && !logWritten)
            {
                // The step-two failure is logged while the run goes on; the parallel group starts after this step.
                logWritten = true;
                Store.AddEvent(plan.Id, RunEvents.ForStep(2, 1, "light", RunEventKind.CheckFailed, logged));
            }

            File.WriteAllText(Path.Combine(ProjectDirectory, name), "content " + Guid.NewGuid());
            return Task.FromResult("Wrote " + name);
        });

        await RepairRunner(agent, Pass, options, health).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Contains(after.Events!, runEvent => runEvent.Kind == RunEventKind.ParallelStarted);
        Assert.DoesNotContain(after.Events!, runEvent => runEvent.Kind == RunEventKind.ParallelFallback);
        FakeStepSession secondStepSession = Assert.Single(agent.Sessions, session => session.Messages[0].Text.Contains("(2 of 4): write the second file", StringComparison.Ordinal));
        Assert.Contains(logged, secondStepSession.Messages[0].Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_parallel_first_attempt_that_ends_before_any_model_call_parks_its_step_at_once_and_records_no_round()
    {
        FleetNodeConfig hub = new("hub", "http://hub.example.test/v1", "m", "hub", "heavy", Fallback: true);
        FleetOptions options = OptionsWithNodes(hub,
            WorkerNodes.Worker(),
            new FleetNodeConfig("worker-b", "http://worker-b.example.test/v1", "m", "worker", "light"));
        var health = new FleetHealthMonitor(options, TestHttpClientFactory.Healthy());
        PlanRecord plan = Store.Approve(Store.Create(TestPlans.Draft("Group", "Two at once", ProjectDirectory,
        [
            new PlanStepInput("write the first file", "detail", ["one.txt"], "check one", "standard"),
            new PlanStepInput("write the second file", "detail", ["two.txt"], "check two", "light", ParallelGroup: "pair"),
            new PlanStepInput("write the third file", "detail", ["three.txt"], "check three", "standard", ParallelGroup: "pair"),
            new PlanStepInput("validate everything", "detail", ["a.cs"], "check all", "standard")
        ])).Id, recoveryScope: PlanRecoveryScope.WorkerOnly, autoRetries: 0)!;
        const string reason = "No model machine may write this step.";
        var agent = new FakeStepAgent((prompt, _, _) =>
        {
            string name = prompt.Contains("write the first file", StringComparison.Ordinal) ? "one.txt"
                : prompt.Contains("write the second file", StringComparison.Ordinal) ? "two.txt"
                : prompt.Contains("write the third file", StringComparison.Ordinal) ? "three.txt" : "a.cs";
            File.WriteAllText(Path.Combine(ProjectDirectory, name), "content " + Guid.NewGuid());
            return Task.FromResult("Wrote " + name);
        });

        await new PlanRunnerBuilder(Store).WithAgent(agent).WithTools(RepairTools(Pass)).WithFleetOptions(options).WithHealthMonitor(health)
            .WithoutDelays().WithEndBeforeModelCall(step => step.Id == 3 ? reason : null).Build()
            .RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Contains(after.Events!, runEvent => runEvent.Kind == RunEventKind.ParallelStarted);
        Assert.Equal([StepStatus.Done, StepStatus.Done, StepStatus.Parked, StepStatus.Pending], after.Steps.Select(step => step.Status));
        Assert.DoesNotContain(agent.Calls, call => call.Prompt.Contains("write the third file", StringComparison.Ordinal));
        Assert.Contains(after.Events!, e => e.StepId == 3 && e.Kind == RunEventKind.AttemptEnded && e.Detail.Contains(reason, StringComparison.Ordinal));
        Assert.Equal("no-model-call", Assert.Single(after.Events!, e => e.Kind == RunEventKind.StepParked).FailureSignature);
        Assert.DoesNotContain(after.Events!, e => e.StepId == 3 && e.Kind == RunEventKind.RoundClassified);
    }
}
