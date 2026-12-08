namespace AgentFleet;

/// <summary>
/// A program to start on the hub: its file, its arguments as one string or as a list, the folder it runs in, and the folder its
/// TEMP, TMP and TMPDIR point at (null keeps the backend's own).
/// </summary>
internal sealed record HubShellCommand(
    string FileName, string? Arguments, IReadOnlyList<string>? ArgumentList, string? WorkingDirectory, string? TempFolder = null)
{
    /// <summary>The arguments as the startup and timeout log lines show them.</summary>
    public string DescribeArguments() => Arguments ?? string.Join(' ', ArgumentList ?? []);
}
