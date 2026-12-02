using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

/// <summary>
/// A parallel group in which one attempt fails outside its own try block. The other attempt of the group already did its
/// work, so its check must still run and its result must still be recorded.
/// </summary>
public sealed partial class PlanRunnerTests
{
    // The second conversation of the run cannot be opened. An attempt opens its conversation before its try block, so this
    // failure reaches the group as an exception rather than as a failed attempt.
    private sealed class SecondConversationFails(FakeStepAgent inner) : IStepAgent
    {
        private int _opened;

        public Task<StepAgentReply> RunStepAsync(string prompt, string tier, CancellationToken cancellationToken) =>
            inner.RunStepAsync(prompt, tier, cancellationToken);

        public Task<StepAgentReply> RunStepAsync(string prompt, string tier, string? machine, CancellationToken cancellationToken) =>
            inner.RunStepAsync(prompt, tier, machine, cancellationToken);

        public IStepSession OpenSession()
        {
            if (Interlocked.Increment(ref _opened) == 2)
            {
                throw new InvalidOperationException("The second conversation could not be opened.");
            }

            return inner.OpenSession();
        }

        public IStepSession OpenSession(string? role) => inner.OpenSession(role);
    }

    [Fact]
    public async Task A_parallel_attempt_that_throws_before_its_try_block_still_lets_the_other_attempt_be_checked()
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
        var inner = new FakeStepAgent((prompt, _, _) =>
        {
            string name = prompt.Contains("write the first file", StringComparison.Ordinal) ? "one.txt" : "two.txt";
            File.WriteAllText(Path.Combine(ProjectDirectory, name), "content " + Guid.NewGuid());
            return Task.FromResult("Wrote " + name);
        });
        PlanRunner runner = new PlanRunnerBuilder(Store)
            .WithTools(RepairTools(Pass))
            .WithAgent(new SecondConversationFails(inner))
            .WithFleetOptions(options)
            .WithHealthMonitor(health)
            .WithTransientDelay(_ => TimeSpan.Zero)
            .WithDelayAsync((_, _) => Task.CompletedTask)
            .Build();

        // The run ends with the exception (the plan queue then blocks the plan and marks the running steps failed).
        await Assert.ThrowsAsync<InvalidOperationException>(() => runner.RunPlanAsync(plan.Id, default));

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.True(File.Exists(Path.Combine(ProjectDirectory, "one.txt")));
        Assert.Contains(after.Events!, runEvent => runEvent.Kind == RunEventKind.CheckPassed && runEvent.StepId == 1);
        Assert.Equal(StepStatus.Done, after.Steps[0].Status);
        // The conversation was never opened, so the attempt never claimed its step: the step is still pending, not failed.
        Assert.Equal(StepStatus.Pending, after.Steps[1].Status);
    }
}
