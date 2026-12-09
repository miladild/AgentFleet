namespace AgentFleet.Tests;

public sealed partial class PlanRunnerTestsOutages : PlanRunnerTestBase
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_worker_check_timeout_with_a_live_session_is_a_failed_check(bool wrapTimeout)
    {
        PlanRecord plan = InterruptedWorkerPlan(out _);
        var workspaces = new FakeWorkerWorkspaceManager(NothingToRecover) { WorkerAnswers = true };
        var agent = FakeStepAgent.Replying("I will make the check finish.");
        Exception timeout = new WorkerCommandTimeoutException("Operation has timed out.",
            new Renci.SshNet.Common.SshOperationTimeoutException("Operation has timed out."));
        if (wrapTimeout) timeout = new InvalidOperationException("wrapped timeout", timeout);
        int checks = 0;

        string Verify(string command)
        {
            if (command == "dotnet build" && checks++ == 0) throw timeout;
            return Pass(command);
        }

        await Runner(agent, Verify, workerWorkspaces: workspaces).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal(2, checks);
        Assert.Contains(agent.Calls.Skip(1), call => call.Prompt.Contains("The check never finished.", StringComparison.Ordinal));
        Assert.Contains(agent.Calls.Skip(1), call => call.Prompt.Contains("Error: command exceeded the 120s timeout and was killed.", StringComparison.Ordinal));
        Assert.Contains(after.Events!, runEvent => runEvent.Kind is RunEventKind.CheckFailed or RunEventKind.FinalValidationFailed);
        Assert.Equal(0, workspaces.Sessions.Sum(session => session.ReconnectCalls));
        Assert.DoesNotContain(after.Events!, runEvent => runEvent.Kind == RunEventKind.RoundClassified &&
            runEvent.FailureClass == nameof(FailureClass.Environment));
        Assert.DoesNotContain(after.Events!, runEvent => runEvent.Kind == RunEventKind.CheckHealed);
    }

    [Fact]
    public async Task A_worker_check_timeout_with_a_dead_session_remains_an_environment_park()
    {
        PlanRecord plan = InterruptedWorkerPlan(out _);
        var workspaces = new FakeWorkerWorkspaceManager(NothingToRecover) { WorkerAnswers = false };
        FakeStepAgent agent = FakeStepAgent.Replying();

        var delays = new List<TimeSpan>();
        await Runner(agent, _ => throw new WorkerCommandTimeoutException("Operation has timed out.",
                new Renci.SshNet.Common.SshOperationTimeoutException("Operation has timed out.")),
            delayAsync: (delay, _) => { delays.Add(delay); return Task.CompletedTask; },
            workerWorkspaces: workspaces).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.Equal(StepStatus.Parked, after.Steps[0].Status);
        PlanRunEvent parked = Assert.Single(after.Events!, runEvent => runEvent.Kind == RunEventKind.StepParked);
        Assert.Equal("environment", parked.FailureSignature);
        Assert.Contains("Worker workspace unavailable:", parked.Detail, StringComparison.Ordinal);
        Assert.Equal(7, workspaces.Sessions.Sum(session => session.ReconnectCalls));
        Assert.Equal([5d, 20d, 60d, 120d, 300d, 600d, 900d], delays.Select(delay => delay.TotalSeconds));
        Assert.Equal(5, after.Events!.Count(runEvent => runEvent.Kind == RunEventKind.Waiting &&
            runEvent.Detail.StartsWith("Worker worker-a is unreachable", StringComparison.Ordinal)));
        Assert.DoesNotContain(after.Events!, runEvent => runEvent.Kind == RunEventKind.CheckHealed);
    }

    [Fact]
    public async Task A_worker_transport_failure_during_a_check_reconnects_and_retries_the_check()
    {
        var setup = NewWorkerSyncPlan();
        var workspaces = new FakeWorkerWorkspaceManager(NothingToRecover);
        await ScratchProject.RunAsync(setup.Project, async () =>
        {
            FakeStepAgent agent = FakeStepAgent.Replying();
            int checks = 0;
            string Verify(string command)
            {
                if (command == "dotnet build" && ++checks == 1)
                    throw new Renci.SshNet.Common.SshConnectionException("Client not connected.");
                return Pass(command);
            }

            await Runner(agent, Verify,
                workerWorkspaces: workspaces, fleetOptions: setup.Options, healthMonitor: setup.Health)
                .RunPlanAsync(setup.Plan.Id, default);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.Equal(PlanStatus.Done, after.Status);
            Assert.Equal(2, checks);
            Assert.Equal(1, workspaces.Sessions.Sum(session => session.ReconnectCalls));
        });
    }

    [Fact]
    public async Task Stop_during_a_long_worker_reconnect_pause_stops_the_plan_without_environment_parking()
    {
        var setup = NewWorkerSyncPlan();
        await ScratchProject.RunAsync(setup.Project, async () =>
        {
            var reachedLongPause = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var workspaces = new FakeWorkerWorkspaceManager(NothingToRecover)
            {
                SyncFailure = new Renci.SshNet.Common.SshConnectionException("Client not connected."),
                SyncFailures = 3
            };
            Task Delay(TimeSpan delay, CancellationToken cancellationToken)
            {
                if (delay >= TimeSpan.FromMinutes(1))
                {
                    reachedLongPause.TrySetResult(true);
                    return Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                }

                cancellationToken.ThrowIfCancellationRequested();
                return Task.CompletedTask;
            }

            var runner = Runner(FakeStepAgent.Replying(), Pass, delayAsync: Delay, workerWorkspaces: workspaces,
                fleetOptions: setup.Options, healthMonitor: setup.Health);
            Task running = runner.RunPlanAsync(setup.Plan.Id, default);
            await reachedLongPause.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.True(runner.Stop(setup.Plan.Id));
            await running.WaitAsync(TimeSpan.FromSeconds(3));

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.Equal(PlanStatus.Blocked, after.Status);
            Assert.Equal(StepStatus.Pending, after.Steps[0].Status);
            Assert.DoesNotContain(after.Events!, runEvent => runEvent.Kind == RunEventKind.StepParked &&
                runEvent.FailureSignature == "environment");
        });
    }

    [Fact]
    public async Task A_plain_ssh_timeout_with_a_live_worker_remains_an_environment_park()
    {
        PlanRecord plan = InterruptedWorkerPlan(out _);
        var workspaces = new FakeWorkerWorkspaceManager(NothingToRecover) { WorkerAnswers = true };
        FakeStepAgent agent = FakeStepAgent.Replying();

        await Runner(agent, _ => throw new Renci.SshNet.Common.SshOperationTimeoutException("Operation has timed out."),
            workerWorkspaces: workspaces).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.Equal(StepStatus.Parked, after.Steps[0].Status);
        PlanRunEvent parked = Assert.Single(after.Events!, runEvent => runEvent.Kind == RunEventKind.StepParked);
        Assert.Equal("environment", parked.FailureSignature);
        Assert.Contains("Worker workspace unavailable:", parked.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("The check never finished.", parked.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_worker_check_that_hits_the_time_limit_is_logged_as_a_time_limit_with_how_long_it_ran()
    {
        PlanRecord plan = InterruptedWorkerPlan(out _);
        var workspaces = new FakeWorkerWorkspaceManager(NothingToRecover) { WorkerAnswers = true };
        var agent = FakeStepAgent.Replying("I will make the check finish.");
        Exception timeout = new WorkerCommandTimeoutException("Operation has timed out.",
            new Renci.SshNet.Common.SshOperationTimeoutException("Operation has timed out."));
        int checks = 0;

        string Verify(string command)
        {
            if (command == "dotnet build" && checks++ == 0) throw timeout;
            return Pass(command);
        }

        await Runner(agent, Verify, workerWorkspaces: workspaces).RunPlanAsync(plan.Id, default);

        PlanRunEvent failed = Store.Get(plan.Id)!.Events!.First(runEvent => runEvent.Kind is RunEventKind.CheckFailed or RunEventKind.FinalValidationFailed);
        Assert.Equal("time-limit", failed.OutcomeClass);
        Assert.NotNull(failed.Seconds);
    }
}
