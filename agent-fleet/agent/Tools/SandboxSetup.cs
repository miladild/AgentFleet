namespace AgentFleet;

/// <summary>
/// Helps set up the code sandbox from the web UI: make an SSH key for the fleet, put its public half on the
/// sandbox machine once with that machine's password, test the connection and Docker, and download the
/// container images before the first real call needs them.
/// </summary>
internal static partial class SandboxSetup
{
    public static readonly string[] Images = ["python:3.12-slim", "node:22-slim"];

    private static readonly object PrepareGate = new();
    private static SandboxPrepareStatus? _prepare;

    public static SandboxPrepareStatus? PrepareStatus => _prepare;

    public static string DefaultKeyPath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh", "agent-fleet_rsa");
}
