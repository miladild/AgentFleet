namespace AgentFleet;

/// <summary>Worker scope is ambient only while a plan step's model and verifier are running.</summary>
internal static class WorkerWorkspaceContext
{
    private static readonly AmbientScope<WorkerWorkspaceSession> Scope = new();

    /// <summary>The worker session of the running step, or null outside a worker scope.</summary>
    public static WorkerWorkspaceSession? Current => Scope.Current;

    /// <summary>Makes the session the worker scope until the returned value is disposed.</summary>
    public static IDisposable Push(WorkerWorkspaceSession session) => Scope.Push(session);

    /// <summary>Leaves the worker scope until disposed, so a command runs on the hub's copy of the project.</summary>
    public static IDisposable Suspend() => Scope.Suspend();
}
