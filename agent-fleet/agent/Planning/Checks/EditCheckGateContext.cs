namespace AgentFleet;

/// <summary>An edit check gate is ambient only while a worker's model is making its edits, like the worker scope.</summary>
internal static class EditCheckContext
{
    private static readonly AmbientScope<EditCheckGate> Scope = new();

    /// <summary>The gate for the worker's edits, or null outside an edit check scope.</summary>
    public static EditCheckGate? Current => Scope.Current;

    /// <summary>Makes the gate the edit check scope until the returned value is disposed.</summary>
    public static IDisposable Push(EditCheckGate gate) => Scope.Push(gate);
}
