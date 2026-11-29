namespace AgentFleet;

/// <summary>Worker scope is ambient only while a plan step's model and verifier are running.</summary>
internal static class WorkerWorkspaceContext
{
    private static readonly AsyncLocal<WorkerWorkspaceSession?> CurrentSession = new();
    public static WorkerWorkspaceSession? Current => CurrentSession.Value;

    public static IDisposable Push(WorkerWorkspaceSession session)
    {
        WorkerWorkspaceSession? previous = CurrentSession.Value;
        CurrentSession.Value = session;
        return new Restore(previous);
    }

    /// <summary>Leaves the worker scope until disposed, so a command runs on the hub's copy of the project.</summary>
    public static IDisposable Suspend()
    {
        WorkerWorkspaceSession? previous = CurrentSession.Value;
        CurrentSession.Value = null;
        return new Restore(previous);
    }

    private sealed class Restore(WorkerWorkspaceSession? previous) : IDisposable
    {
        public void Dispose() => CurrentSession.Value = previous;
    }
}
