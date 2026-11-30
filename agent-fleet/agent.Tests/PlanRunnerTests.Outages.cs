using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

public sealed partial class PlanRunnerTests
{
    [Fact]
    public async Task When_no_machine_answers_the_step_waits_without_spending_its_attempts()
    {
        PlanRecord plan = ApprovedPlan(Step("during a reboot", tier: "standard"));
        int calls = 0;
        var agent = new FakeStepAgent((_, _, _) => ++calls <= 12
            ? throw new HttpRequestException("No connection could be made because the target machine actively refused it.")
            : Task.FromResult("fine"));

        await Runner(agent, Pass).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        // Twelve outages and then the first real attempt, still on the step's own tier: nothing was escalated.
        Assert.Equal(13, agent.Calls.Count);
        Assert.All(agent.Calls, call => Assert.Equal("standard", call.Tier));
        Assert.Equal(12, after.Events!.Count(e => e.Kind == RunEventKind.Waiting));
        Assert.Equal(1, after.Steps[0].Attempts);
        Assert.Contains("does not count as an attempt", after.Events!.First(e => e.Kind == RunEventKind.Waiting).Detail);
    }

    [Fact]
    public async Task An_outage_keeps_waiting_past_the_former_eight_wait_limit()
    {
        PlanRecord plan = ApprovedPlan(Step("long reboot"));
        int calls = 0;
        var agent = new FakeStepAgent((_, _, _) => ++calls <= 20
            ? throw new HttpRequestException("unreachable")
            : Task.FromResult("fine"));

        await Runner(agent, Pass).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal(21, agent.Calls.Count);
        Assert.Equal(20, after.Events!.Count(e => e.Kind == RunEventKind.Waiting));
        Assert.Equal(1, after.Steps[0].Attempts);
    }

    [Fact]
    public async Task Model_outage_uses_same_tier_alternate_then_hub_only_when_scope_allows()
    {
        FleetNodeConfig hub = new("hub", "http://hub.example.test/v1", "m", "hub", "heavy", Fallback: true);
        FleetNodeConfig workerA = new("worker-a", "http://worker-a.example.test/v1", "m", "worker", "standard");
        FleetOptions workerOptions = OptionsWithNodes(
            hub,
            workerA,
            new FleetNodeConfig("worker-b", "http://worker-b.example.test/v1", "m", "worker", "standard"));
        var workerHealth = new FleetHealthMonitor(workerOptions, new HealthyNodeFactory());
        FleetOptions hubOptions = OptionsWithNodes(hub, workerA);
        var hubHealth = new FleetHealthMonitor(hubOptions, new HealthyNodeFactory());

        async Task<(string[] Machines, PlanRecord Plan)> RunPinnedAsync(FleetOptions options, FleetHealthMonitor health, bool allowHub)
        {
            PlanRecord plan = NewPlan(Step("recover", tier: "standard"));
            plan = Store.SelectMachine(plan.Id, 1, "worker-a", out string? selectError)!;
            Assert.Null(selectError);
            plan = Store.Approve(plan.Id, recoveryScope: allowHub ? PlanRecoveryScope.AllowHubRescue : PlanRecoveryScope.WorkerOnly, autoRetries: 0)!;
            int calls = 0;
            var agent = new FakeStepAgent((_, _, _) => ++calls == 1
                ? throw new HttpRequestException("model server unavailable")
                : Task.FromResult("finished"));
            var runner = new PlanRunner(Store,
                new PlanTools(Store, Valid, (command, _, _) => Task.FromResult(Pass(command))),
                agent, NullLogger.Instance, fleetOptions: options, healthMonitor: health,
                transientDelay: _ => TimeSpan.Zero, delayAsync: (_, _) => Task.CompletedTask);

            await runner.RunPlanAsync(plan.Id, default);
            PlanRecord after = Store.Get(plan.Id)!;
            Assert.Equal(PlanStatus.Done, after.Status);
            return (agent.Calls.Select(call => call.Machine!).ToArray(), after);
        }

        (string[] sameTierMachines, PlanRecord sameTierPlan) = await RunPinnedAsync(workerOptions, workerHealth, allowHub: false);
        Assert.Equal(["worker-a", "worker-b"], sameTierMachines);
        Assert.Contains(sameTierPlan.Events!, runEvent => runEvent.Kind == RunEventKind.RecoveryRouted && runEvent.ModelNode == "worker-b");

        (string[] waitingMachines, PlanRecord waitingPlan) = await RunPinnedAsync(hubOptions, hubHealth, allowHub: false);
        Assert.Equal(["worker-a", "worker-a"], waitingMachines);
        Assert.Contains(waitingPlan.Events!, runEvent => runEvent.Kind == RunEventKind.InferenceProbePassed && runEvent.Node == "worker-a");

        (string[] hubMachines, PlanRecord hubPlan) = await RunPinnedAsync(hubOptions, hubHealth, allowHub: true);
        Assert.Equal(["worker-a", "hub"], hubMachines);
        Assert.Contains(hubPlan.Events!, runEvent => runEvent.Kind == RunEventKind.RecoveryRouted && runEvent.ModelNode == "hub");
    }

    [Fact]
    public async Task A_worker_ssh_transport_failure_waits_and_retries_on_the_same_worker_even_when_hub_rescue_is_allowed()
    {
        FleetNodeConfig hub = new("hub", "http://hub.example.test/v1", "m", "hub", "heavy", Fallback: true);
        FleetNodeConfig worker = new("worker-a", "http://worker.example.test/v1", "m", "worker", "standard");
        FleetOptions options = OptionsWithNodes(hub, worker);
        var health = new FleetHealthMonitor(options, new HealthyNodeFactory());
        PlanRecord plan = NewPlan(Step("recover worker connection", tier: "standard"));
        plan = Store.SelectMachine(plan.Id, 1, "worker-a", out string? selectionError)!;
        Assert.Null(selectionError);
        plan = Store.Approve(plan.Id, recoveryScope: PlanRecoveryScope.AllowHubRescue, autoRetries: 0)!;
        int calls = 0;
        var agent = new FakeStepAgent((_, _, _) => ++calls == 1
            ? throw new Renci.SshNet.Common.SshConnectionException("Client not connected.")
            : Task.FromResult("finished"));

        await new PlanRunner(Store, new PlanTools(Store, Valid, (command, _, _) => Task.FromResult(Pass(command))),
                agent, NullLogger.Instance, fleetOptions: options, healthMonitor: health,
                transientDelay: _ => TimeSpan.Zero, delayAsync: (_, _) => Task.CompletedTask)
            .RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal(["worker-a", "worker-a"], agent.Calls.Select(call => call.Machine));
        Assert.Contains(after.Events!, runEvent => runEvent.Kind == RunEventKind.Waiting &&
            runEvent.Detail.StartsWith("Infra failure on worker-a:", StringComparison.Ordinal));
        Assert.DoesNotContain(after.Events!, runEvent => runEvent.Kind == RunEventKind.RecoveryRouted && runEvent.ModelNode == "hub");
    }

    [Fact]
    public async Task An_outage_waits_only_until_the_plan_deadline()
    {
        PlanRecord plan = ApprovedPlan(Step("machines gone"));
        DateTimeOffset fakeNow = DateTimeOffset.UtcNow;
        DateTimeOffset deadline = fakeNow.AddSeconds(20);
        plan = Store.Update(plan.Id, current => current with { RunDeadlineUtc = deadline })!;
        var agent = new FakeStepAgent((_, _, _) => throw new HttpRequestException("unreachable"));
        int waits = 0;
        Task Delay(TimeSpan delay, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            fakeNow = ++waits < 20 ? fakeNow + delay : deadline;
            return Task.CompletedTask;
        }

        await Runner(agent, Pass, transientDelay: _ => TimeSpan.FromSeconds(1), delayAsync: Delay, utcNow: () => fakeNow)
            .RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.Equal(20, agent.Calls.Count);
        Assert.Equal(20, after.Events!.Count(runEvent => runEvent.Kind == RunEventKind.Waiting));
        Assert.Contains(after.Events!, runEvent => runEvent.Kind == RunEventKind.RunDeadlineExceeded);
        Assert.Contains("deadline", after.Steps[0].Note, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_worker_transport_staging_failure_waits_without_spending_an_attempt_until_deadline()
    {
        DateTimeOffset fakeNow = DateTimeOffset.UtcNow;
        string project = Path.Combine(Path.GetTempPath(), "fleet-recovery-test-" + Guid.NewGuid().ToString("N"));
        string keyPath = Path.Combine(project, "worker-key.pem");
        Directory.CreateDirectory(project);
        using (RSA rsa = RSA.Create(2048)) File.WriteAllText(keyPath, rsa.ExportRSAPrivateKeyPem());
        File.WriteAllText(Path.Combine(project, "a.cs"), "class Sample { }");

        try
        {
            IConfiguration configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["FLEET_CONFIG_PATH"] = Path.Combine(PlansDirectory, "staging-fleet.config.json")
                })
                .Build();
            var configStore = new FleetConfigStore(configuration);
            configStore.Save(configStore.Current with
            {
                Nodes =
                [
                    new FleetNodeConfig("hub", "http://hub.example.test/v1", "m", "hub", "heavy", Fallback: true),
                    new FleetNodeConfig("worker-a", "http://worker-a.example.test/v1", "m", "worker", "standard",
                        Workspace: new FleetWorkerWorkspaceConfig("127.0.0.1", "test-user", keyPath,
                            "SHA256:synthetic-host-key", "/tmp/fleet-test/workspaces", "linux", Port: 1))
                ]
            });
            FleetOptions options = FleetOptions.Load(configuration, configStore);
            PlanRecord plan = NewPlan(Step("stage on worker", tier: "standard"));
            plan = Store.Update(plan.Id, current => current with
            {
                WorkingDirectory = project,
                RunDeadlineUtc = fakeNow.AddSeconds(10)
            })!;
            plan = Store.SelectMachine(plan.Id, 1, "worker-a", out string? selectError)!;
            Assert.Null(selectError);
            plan = Store.Approve(plan.Id, autoRetries: 0)!;
            plan = Store.Update(plan.Id, current => current with { RunDeadlineUtc = fakeNow.AddSeconds(10) })!;

            var workspaces = new WorkerWorkspaceManager(options, NullLogger.Instance, TimeSpan.FromSeconds(1));
            var runner = new PlanRunner(Store,
                new PlanTools(Store, Valid, (command, _, _) => Task.FromResult(Pass(command))),
                Agent(), NullLogger.Instance, fleetOptions: options, workerWorkspaces: workspaces,
                transientDelay: _ => TimeSpan.FromSeconds(10),
                delayAsync: (delay, cancellationToken) => { cancellationToken.ThrowIfCancellationRequested(); fakeNow += delay; return Task.CompletedTask; },
                utcNow: () => fakeNow);
            await runner.RunPlanAsync(plan.Id, default);

            PlanRecord after = Store.Get(plan.Id)!;
            Assert.Equal(PlanStatus.Blocked, after.Status);
            Assert.Equal(0, after.Steps[0].Attempts);
            Assert.Contains(after.Events!, runEvent => runEvent.Kind == RunEventKind.Waiting && runEvent.WorkspaceNode == "worker-a");
            Assert.Contains(after.Events!, runEvent => runEvent.Kind == RunEventKind.RunDeadlineExceeded);
            Assert.Contains(after.Events!, runEvent => runEvent.Kind == RunEventKind.RoundClassified && runEvent.FailureClass == nameof(FailureClass.Infra));
        }
        finally
        {
            Directory.Delete(project, recursive: true);
        }
    }

    [Fact]
    public async Task An_interrupted_worker_without_its_saved_baseline_blocks_without_replaying()
    {
        PlanRecord plan = ApprovedPlan(Step("interrupted worker"));
        Store.Update(plan.Id, current => current with
        {
            Status = PlanStatus.Running,
            Steps = current.Steps.Select(step => step with { Status = StepStatus.Running, Attempts = 1 }).ToList()
        });
        Store.AddEvent(plan.Id, 1, 1, RunEventKind.WorkspaceStaged, "standard", "worker-a",
            "Staged the project on this worker.", modelNode: "worker-a", workspaceNode: "worker-a");
        FakeStepAgent agent = Agent();

        await Runner(agent, Pass).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.Empty(agent.Calls);
        Assert.Contains("without a recoverable staged baseline", after.Steps[0].Note);
    }

    [Fact]
    public async Task A_reconciled_worker_snapshot_does_not_need_its_deleted_baseline_after_restart()
    {
        PlanRecord plan = ApprovedPlan(Step("reconciled worker"));
        Store.Update(plan.Id, current => current with
        {
            Status = PlanStatus.Running,
            Steps = current.Steps.Select(step => step with { Status = StepStatus.Running, Attempts = 1 }).ToList()
        });
        Store.AddEvent(plan.Id, 1, 1, RunEventKind.WorkspaceStaged, "standard", "worker-a",
            "Staged the project on this worker.", modelNode: "worker-a", workspaceNode: "worker-a");
        Store.AddEvent(plan.Id, 1, 1, RunEventKind.WorkspaceReconciled, "standard", "worker-a",
            "The snapshot was compared with the hub and safely re-staged.", modelNode: "worker-a", workspaceNode: "worker-a");
        FakeStepAgent agent = Agent();

        await Runner(agent, Pass).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Single(agent.Calls);
        Assert.Contains(after.Events!, runEvent => runEvent.Kind == RunEventKind.AttemptStarted && runEvent.Attempt == 2);
    }

    [Fact]
    public async Task Restart_with_unchanged_worker_files_replays_the_same_attempt()
    {
        PlanRecord plan = InterruptedWorkerPlan(out _);
        var recovery = new WorkerWorkspaceRecoveryAnalysis([], [], []);
        var workspaces = new FakeWorkerWorkspaceManager(recovery);
        FakeStepAgent agent = Agent();

        await Runner(agent, Pass, workerWorkspaces: workspaces).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal(1, after.Steps[0].Attempts);
        Assert.Equal(1, workspaces.ResumeCalls);
        Assert.Contains(after.Events!, runEvent => runEvent.Kind == RunEventKind.WorkspaceReconciled && runEvent.Detail.Contains("match their saved staged baseline", StringComparison.Ordinal));
        Assert.Contains(after.Events!, runEvent => runEvent.Kind == RunEventKind.WorkspaceStaged && runEvent.Attempt == 1);
        Assert.Single(agent.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_worker_check_timeout_with_a_live_session_is_a_failed_check(bool wrapTimeout)
    {
        PlanRecord plan = InterruptedWorkerPlan(out _);
        var workspaces = new FakeWorkerWorkspaceManager(new WorkerWorkspaceRecoveryAnalysis([], [], [])) { WorkerAnswers = true };
        var agent = Agent("I will make the check finish.");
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
        var workspaces = new FakeWorkerWorkspaceManager(new WorkerWorkspaceRecoveryAnalysis([], [], [])) { WorkerAnswers = false };
        FakeStepAgent agent = Agent();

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
        var workspaces = new FakeWorkerWorkspaceManager(new WorkerWorkspaceRecoveryAnalysis([], [], []));
        try
        {
            FakeStepAgent agent = Agent();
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
        }
        finally
        {
            Directory.Delete(setup.Project, recursive: true);
        }
    }

    [Fact]
    public async Task Stop_during_a_long_worker_reconnect_pause_stops_the_plan_without_environment_parking()
    {
        var setup = NewWorkerSyncPlan();
        try
        {
            var reachedLongPause = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var workspaces = new FakeWorkerWorkspaceManager(new WorkerWorkspaceRecoveryAnalysis([], [], []))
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

            var runner = Runner(Agent(), Pass, delayAsync: Delay, workerWorkspaces: workspaces,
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
        }
        finally
        {
            Directory.Delete(setup.Project, recursive: true);
        }
    }

    [Fact]
    public async Task A_plain_ssh_timeout_with_a_live_worker_remains_an_environment_park()
    {
        PlanRecord plan = InterruptedWorkerPlan(out _);
        var workspaces = new FakeWorkerWorkspaceManager(new WorkerWorkspaceRecoveryAnalysis([], [], [])) { WorkerAnswers = true };
        FakeStepAgent agent = Agent();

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
    public async Task A_worker_sync_that_fails_twice_uses_the_first_two_reconnect_pauses()
    {
        var delays = new List<TimeSpan>();
        var worker = new FakeWorkerWorkspaceSession("worker-a")
        {
            SyncFailure = new Renci.SshNet.Common.SshConnectionException("Connection lost."),
            SyncFailuresRemaining = 2
        };

        await Runner(Agent(), Pass, delayAsync: (delay, _) => { delays.Add(delay); return Task.CompletedTask; })
            .SyncToHubWithReconnectAsync(worker, default);

        Assert.Equal(3, worker.SyncCalls);
        Assert.Equal(2, worker.ReconnectCalls);
        Assert.Equal([5d, 20d], delays.Select(delay => delay.TotalSeconds));
    }

    [Fact]
    public async Task A_worker_sync_connection_failure_reconnects_and_retries_in_the_plan()
    {
        var setup = NewWorkerSyncPlan();
        try
        {
            var workspaces = new FakeWorkerWorkspaceManager(new WorkerWorkspaceRecoveryAnalysis([], [], []))
            {
                SyncFailure = new Renci.SshNet.Common.SshConnectionException("Connection lost."),
                SyncFailures = 1
            };

            await Runner(Agent(), Pass, workerWorkspaces: workspaces, fleetOptions: setup.Options, healthMonitor: setup.Health)
                .RunPlanAsync(setup.Plan.Id, default);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.Equal(PlanStatus.Done, after.Status);
            Assert.Equal(1, Assert.Single(workspaces.Sessions).ReconnectCalls);
            Assert.DoesNotContain(after.Events!, runEvent => runEvent.Kind == RunEventKind.StepParked);
        }
        finally
        {
            Directory.Delete(setup.Project, recursive: true);
        }
    }

    [Fact]
    public async Task A_transport_failure_from_reconnect_uses_the_next_pause()
    {
        var delays = new List<TimeSpan>();
        var worker = new FakeWorkerWorkspaceSession("worker-a")
        {
            SyncFailure = new Renci.SshNet.Common.SshConnectionException("Connection lost."),
            SyncFailuresRemaining = 1,
            ReconnectFailure = new Renci.SshNet.Common.SshConnectionException("Reconnect failed."),
            ReconnectFailuresRemaining = 1
        };

        await Runner(Agent(), Pass, delayAsync: (delay, _) => { delays.Add(delay); return Task.CompletedTask; })
            .SyncToHubWithReconnectAsync(worker, default);

        Assert.Equal(2, worker.SyncCalls);
        Assert.Equal(2, worker.ReconnectCalls);
        Assert.Equal([5d, 20d], delays.Select(delay => delay.TotalSeconds));
    }

    [Fact]
    public async Task A_worker_sync_connection_failure_that_repeats_parks_as_environment()
    {
        var setup = NewWorkerSyncPlan();
        try
        {
            var delays = new List<TimeSpan>();
            var workspaces = new FakeWorkerWorkspaceManager(new WorkerWorkspaceRecoveryAnalysis([], [], []))
            {
                SyncFailure = new Renci.SshNet.Common.SshConnectionException("Connection lost."),
                SyncFailures = 8
            };

            await Runner(Agent(), Pass, delayAsync: (delay, _) => { delays.Add(delay); return Task.CompletedTask; },
                    workerWorkspaces: workspaces, fleetOptions: setup.Options, healthMonitor: setup.Health)
                .RunPlanAsync(setup.Plan.Id, default);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.Equal(PlanStatus.Blocked, after.Status);
            Assert.Equal(StepStatus.Parked, after.Steps[0].Status);
            FakeWorkerWorkspaceSession worker = Assert.Single(workspaces.Sessions);
            Assert.Equal(8, worker.SyncCalls);
            Assert.Equal(7, worker.ReconnectCalls);
            Assert.Equal([5d, 20d, 60d, 120d, 300d, 600d, 900d], delays.Select(delay => delay.TotalSeconds));
            Assert.Equal(2005d, delays.Sum(delay => delay.TotalSeconds));
            Assert.Equal(5, after.Events!.Count(runEvent => runEvent.Kind == RunEventKind.Waiting &&
                runEvent.Detail.StartsWith("Worker worker-a is unreachable", StringComparison.Ordinal)));
            Assert.Equal("environment", Assert.Single(after.Events!, runEvent => runEvent.Kind == RunEventKind.StepParked).FailureSignature);
        }
        finally
        {
            Directory.Delete(setup.Project, recursive: true);
        }
    }

    [Fact]
    public async Task A_non_transport_worker_sync_failure_does_not_reconnect()
    {
        var setup = NewWorkerSyncPlan();
        try
        {
            var delays = new List<TimeSpan>();
            var workspaces = new FakeWorkerWorkspaceManager(new WorkerWorkspaceRecoveryAnalysis([], [], []))
            {
                SyncFailure = new InvalidOperationException("Synthetic sync failure."),
                SyncFailures = 1
            };

            await Runner(Agent(), Pass, delayAsync: (delay, _) => { delays.Add(delay); return Task.CompletedTask; },
                    workerWorkspaces: workspaces, fleetOptions: setup.Options, healthMonitor: setup.Health)
                .RunPlanAsync(setup.Plan.Id, default);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.Equal(PlanStatus.Blocked, after.Status);
            Assert.Equal(StepStatus.Parked, after.Steps[0].Status);
            FakeWorkerWorkspaceSession worker = Assert.Single(workspaces.Sessions);
            Assert.Equal(1, worker.SyncCalls);
            Assert.Equal(0, worker.ReconnectCalls);
            Assert.DoesNotContain(delays, delay => delay != TimeSpan.Zero);
            Assert.Equal("environment", Assert.Single(after.Events!, runEvent => runEvent.Kind == RunEventKind.StepParked).FailureSignature);
        }
        finally
        {
            Directory.Delete(setup.Project, recursive: true);
        }
    }

    [Fact]
    public async Task Restart_with_safe_worker_edits_runs_the_check_without_another_model_call()
    {
        PlanRecord plan = InterruptedWorkerPlan(out _);
        var recovery = new WorkerWorkspaceRecoveryAnalysis(["a.cs"], ["a.cs"], []);
        var workspaces = new FakeWorkerWorkspaceManager(recovery);
        FakeStepAgent agent = Agent();
        int checks = 0;

        await Runner(agent, command => { if (command == "dotnet build") checks++; return Pass(command); }, workerWorkspaces: workspaces)
            .RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.True(after.Status == PlanStatus.Done, string.Join(Environment.NewLine, after.Events!.Select(runEvent => $"{runEvent.Kind}: {runEvent.Detail}")));
        Assert.Equal(1, after.Steps[0].Attempts);
        Assert.Equal(1, checks);
        Assert.Empty(agent.Calls);
        Assert.Contains(after.Events!, runEvent => runEvent.Kind == RunEventKind.WorkspaceReconciled && runEvent.Detail.Contains("a.cs", StringComparison.Ordinal));
        Assert.Contains(after.Events!, runEvent => runEvent.Kind == RunEventKind.CheckPassed && runEvent.Attempt == 1);
    }

    [Fact]
    public async Task Restart_with_conflicting_worker_edits_blocks_without_running_the_check()
    {
        PlanRecord plan = InterruptedWorkerPlan(out _);
        var recovery = new WorkerWorkspaceRecoveryAnalysis(["a.cs"], [], ["a.cs"]);
        var workspaces = new FakeWorkerWorkspaceManager(recovery);
        FakeStepAgent agent = Agent();
        int checks = 0;

        await Runner(agent, command => { if (command == "dotnet build") checks++; return Pass(command); }, workerWorkspaces: workspaces)
            .RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.Equal(1, workspaces.ResumeCalls);
        Assert.Equal(0, checks);
        Assert.Empty(agent.Calls);
        Assert.Contains("a.cs", after.Steps[0].Note);
        Assert.Contains("Nothing was overwritten", after.Steps[0].Note);
    }

    [Fact]
    public async Task Unknown_model_exceptions_wait_at_their_minimum_pacing_and_park_after_five()
    {
        PlanRecord plan = ApprovedPlan(Step("unknown errors"));
        var delays = new List<TimeSpan>();
        var agent = new FakeStepAgent((_, _, _) => throw new InvalidOperationException("unexpected model failure"));

        await Runner(agent, Pass, delayAsync: (delay, _) => { delays.Add(delay); return Task.CompletedTask; })
            .RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.Equal(5, agent.Calls.Count);
        Assert.Equal([20d, 40d, 60d, 80d], delays.Select(delay => delay.TotalSeconds));
        Assert.Contains("InvalidOperationException", after.Steps[0].Note);
        Assert.Contains("five unknown failures", after.Steps[0].Note);
    }

    [Theory]
    [InlineData(typeof(HttpRequestException), true)]
    [InlineData(typeof(System.Net.Sockets.SocketException), true)]
    [InlineData(typeof(TimeoutException), true)]
    [InlineData(typeof(InvalidOperationException), false)]
    [InlineData(typeof(ArgumentException), false)]
    public void Outages_are_told_apart_from_other_failures(Type type, bool transient) =>
        Assert.Equal(transient, PlanRunner.IsTransient((Exception)Activator.CreateInstance(type)!));

    [Fact]
    public void An_outage_wrapped_in_another_exception_is_still_an_outage() =>
        Assert.True(PlanRunner.IsTransient(new InvalidOperationException("wrapper", new HttpRequestException("refused"))));
}
