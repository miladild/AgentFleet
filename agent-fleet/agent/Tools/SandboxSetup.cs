namespace AgentFleet;

/// <summary>
/// Helps set up the code sandbox from the web UI: make an SSH key for the fleet, put its public half on the
/// sandbox machine once with that machine's password, test the connection and Docker, and download the
/// container images before the first real call needs them.
/// </summary>
internal static partial class SandboxSetup
{
    /// <summary>The container images the sandbox needs, downloaded before the first real call so that call does not wait on a pull.</summary>
    public static readonly string[] Images = ["python:3.12-slim", "node:22-slim"];

    private static readonly object PrepareGate = new();
    private static SandboxPrepareStatus? _prepare;

    /// <summary>The state of the image download job, or null when no download has been started.</summary>
    public static SandboxPrepareStatus? PrepareStatus => _prepare;

    /// <summary>The key file the setup uses when the settings do not name one: a file in the user's .ssh folder.</summary>
    public static string DefaultKeyPath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh", "agent-fleet_rsa");
}
