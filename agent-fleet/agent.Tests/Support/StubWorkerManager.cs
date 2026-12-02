namespace AgentFleet.Tests;

/// <summary>
/// A workspace manager whose staging and recovery answers come from the test. Every session it stages is kept in
/// <see cref="Sessions"/>, oldest first. The factories below cover the common answers; the constructor takes both when a
/// test needs staging and recovery together.
/// </summary>
internal sealed class StubWorkerManager(
    Func<string, IWorkerWorkspaceSession> stage,
    Func<WorkerWorkspaceBaseline, WorkerWorkspaceResume> resume) : IWorkerWorkspaceManager
{
    /// <summary>Every session staging handed out, oldest first.</summary>
    public List<IWorkerWorkspaceSession> Sessions { get; } = [];

    /// <summary>Stages a session for each machine with the given factory; recovery is not expected in such a test.</summary>
    public static StubWorkerManager Stage(Func<string, IWorkerWorkspaceSession> create) =>
        new(create, _ => throw new InvalidOperationException("No interrupted worker is part of these tests."));

    /// <summary>A manager whose staging throws the given error.</summary>
    public static StubWorkerManager StageFails(Exception error) =>
        new(_ => throw error, _ => throw new InvalidOperationException("No interrupted worker is part of these tests."));

    /// <summary>A manager whose recovery throws the given error; staging is not expected in such a test.</summary>
    public static StubWorkerManager ResumeFails(Exception error) =>
        new(_ => throw new NotSupportedException("No staging in these tests."), _ => throw error);

    /// <summary>A manager whose recovery answers with the given result; staging is not expected in such a test.</summary>
    public static StubWorkerManager ResumeReturns(WorkerWorkspaceResume resume) =>
        new(_ => throw new NotSupportedException("No staging in these tests."), _ => resume);

    public Task<IWorkerWorkspaceSession> StageAsync(PlanRecord plan, PlanStep step, string machine, CancellationToken cancellationToken)
    {
        try
        {
            IWorkerWorkspaceSession session = stage(machine);
            Sessions.Add(session);
            return Task.FromResult(session);
        }
        catch (Exception error)
        {
            return Task.FromException<IWorkerWorkspaceSession>(error);
        }
    }

    public Task<WorkerWorkspaceResume> ResumeInterruptedAsync(PlanRecord plan, PlanStep step, WorkerWorkspaceBaseline baseline,
        CancellationToken cancellationToken)
    {
        try
        {
            return Task.FromResult(resume(baseline));
        }
        catch (Exception error)
        {
            return Task.FromException<WorkerWorkspaceResume>(error);
        }
    }

    public Task<FailFirstCheckResult> RunScratchCheckAsync(ScratchCheckTarget target, IWorkerWorkspaceSession workspace,
        IReadOnlyDictionary<string, byte[]?> overlay, string command, CancellationToken cancellationToken) =>
        Task.FromException<FailFirstCheckResult>(new NotSupportedException("Scratch checks are not run by this stub."));
}
