namespace AgentFleet.Tests;

/// <summary>
/// Records what the runner asks of the workers and answers from the test: staging hands out <see cref="FakeWorkerWorkspaceSession"/>s,
/// recovery answers with the analysis the test gives, and scratch checks fail unless the test says otherwise.
/// </summary>
internal sealed class FakeWorkerWorkspaceManager(WorkerWorkspaceRecoveryAnalysis recovery) : IWorkerWorkspaceManager
{
    public List<string> StagedMachines { get; } = [];

    /// <summary>The plan and step each staging was given, oldest first (the plan as it was when the round started).</summary>
    public List<WorkerStepScope> StagedWith { get; } = [];
    public List<FakeWorkerWorkspaceSession> Sessions { get; } = [];
    public int ResumeCalls { get; private set; }
    public bool WorkerAnswers { get; set; } = true;
    public Exception? SyncFailure { get; set; }
    public int SyncFailures { get; set; }

    /// <summary>How many syncs of each session succeed before its failures start (none by default).</summary>
    public int SyncsBeforeFailures { get; set; }

    /// <summary>The manager's methods in the order they were called, by name.</summary>
    public List<string> Methods { get; } = [];

    /// <summary>Every scratch check asked for, oldest first. The default answer is a failing check (the old code failed).</summary>
    public List<FakeScratchCall> ScratchCalls { get; } = [];

    public Func<FakeScratchCall, Task<FailFirstCheckResult>>? ScratchBehaviour { get; set; }

    /// <summary>What each session's restore of frozen test files reports as put back (none by default).</summary>
    public Func<IReadOnlyList<string>>? FrozenRestore { get; set; }

    /// <summary>What entering a session does (nothing by default); a test sets it to make a real worker scope current.</summary>
    public Func<IDisposable>? EnterScope { get; set; }

    public Task<FailFirstCheckResult> RunScratchCheckAsync(ScratchCheckTarget target, IWorkerWorkspaceSession workspace,
        IReadOnlyDictionary<string, byte[]?> overlay, string command, CancellationToken cancellationToken)
    {
        var call = new FakeScratchCall(target.PlanId, target.StepId, target.Machine, workspace, new Dictionary<string, byte[]?>(overlay), command);
        Methods.Add(nameof(RunScratchCheckAsync));
        ScratchCalls.Add(call);
        return ScratchBehaviour?.Invoke(call) ?? Task.FromResult(new FailFirstCheckResult(1, "Exit code: 1", 0.1));
    }

    private FakeWorkerWorkspaceSession CreateSession(string machine)
    {
        var session = new FakeWorkerWorkspaceSession(machine)
        {
            Answers = WorkerAnswers,
            SyncFailure = SyncFailure,
            SyncFailuresRemaining = SyncFailures,
            SyncsBeforeFailures = SyncsBeforeFailures,
            RestoreFrozen = FrozenRestore,
            EnterScope = EnterScope
        };
        Sessions.Add(session);
        return session;
    }

    public Task<IWorkerWorkspaceSession> StageAsync(WorkerStepScope scope, string machine, CancellationToken cancellationToken)
    {
        StagedMachines.Add(machine);
        StagedWith.Add(scope);
        Methods.Add(nameof(StageAsync));
        return Task.FromResult<IWorkerWorkspaceSession>(CreateSession(machine));
    }

    public Task<WorkerWorkspaceResume> ResumeInterruptedAsync(WorkerStepScope scope,
        WorkerWorkspaceBaseline baseline, CancellationToken cancellationToken)
    {
        ResumeCalls++;
        Methods.Add(nameof(ResumeInterruptedAsync));
        return Task.FromResult(new WorkerWorkspaceResume(recovery.Safe
            ? CreateSession(baseline.Machine)
            : null, recovery));
    }
}

/// <summary>A worker session whose sync, reconnect and answers fail or succeed as the test scripts them.</summary>
internal sealed class FakeWorkerWorkspaceSession(string machine) : StubWorkerSession(machine)
{
    public bool Answers { get; set; } = true;
    public Exception? SyncFailure { get; set; }
    public int SyncFailuresRemaining { get; set; }
    public int SyncsBeforeFailures { get; set; }
    public int SyncCalls { get; private set; }
    public int ReconnectCalls { get; private set; }
    public Exception? ReconnectFailure { get; set; }
    public int ReconnectFailuresRemaining { get; set; }
    public Func<IReadOnlyList<string>>? RestoreFrozen { get; set; }
    public Func<IDisposable>? EnterScope { get; set; }

    public override IDisposable Enter() => EnterScope?.Invoke() ?? NoopDisposable.Instance;

    public override Task<bool> AnswersAsync(CancellationToken cancellationToken) => Task.FromResult(Answers);

    public override Task SyncToHubAsync(CancellationToken cancellationToken)
    {
        SyncCalls++;
        if (SyncCalls <= SyncsBeforeFailures) return Task.CompletedTask;
        if (SyncFailuresRemaining > 0)
        {
            SyncFailuresRemaining--;
            throw SyncFailure ?? new InvalidOperationException("Synthetic sync failure.");
        }

        return Task.CompletedTask;
    }

    public override Task<IReadOnlyList<string>> RestoreFrozenTestsAsync(CancellationToken cancellationToken) =>
        Task.FromResult(RestoreFrozen?.Invoke() ?? (IReadOnlyList<string>)[]);

    public override Task ReconnectAsync(CancellationToken cancellationToken)
    {
        ReconnectCalls++;
        if (ReconnectFailuresRemaining > 0)
        {
            ReconnectFailuresRemaining--;
            throw ReconnectFailure ?? new Renci.SshNet.Common.SshConnectionException("Reconnect failed.");
        }

        return Task.CompletedTask;
    }
}
