namespace AgentFleet;

/// <summary>
/// The check that follows a worker's file writes and edits, as the workspace tools see it: they call it around each mutation and
/// do not know what it runs. The planning layer provides the implementation (<see cref="EditCheckGate"/>).
/// </summary>
internal interface IEditCheck
{
    /// <summary>True once the model's round should end: every check passes and no listed file is left unchanged, or the run stalled.</summary>
    bool StopRequested { get; }

    /// <summary>Gives up the check for the rest of the attempt. The files are left as they are.</summary>
    /// <param name="reason">Why the check was given up, in words for the log.</param>
    void Disable(string reason);

    /// <summary>Called before a write or edit. The first call runs the baseline check.</summary>
    /// <param name="path">The file about to change, as the model spelled it.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>A task that completes when the check has looked at the project as it is.</returns>
    Task BeforeMutationAsync(string path, CancellationToken cancellationToken);

    /// <summary>Called after a write or edit that succeeded; returns the tool reply, possibly with the check's verdict added or the edit refused.</summary>
    /// <param name="path">The file that changed, as the model spelled it.</param>
    /// <param name="toolReply">What the tool said about the edit.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The reply the model gets.</returns>
    Task<string> AfterMutationAsync(string path, string toolReply, CancellationToken cancellationToken);
}

/// <summary>An edit check is ambient only while a worker's model is making its edits, like the worker scope.</summary>
internal static class EditCheckContext
{
    private static readonly AmbientScope<IEditCheck> Scope = new();

    /// <summary>The check for the worker's edits, or null outside an edit check scope.</summary>
    public static IEditCheck? Current => Scope.Current;

    /// <summary>Makes the check the edit check scope until the returned value is disposed.</summary>
    public static IDisposable Push(IEditCheck check) => Scope.Push(check);
}
