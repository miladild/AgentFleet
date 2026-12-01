namespace AgentFleet;

/// <summary>A program to start on the hub: its file, its arguments as one string or as a list, and the folder it runs in.</summary>
internal sealed record HubShellCommand(string FileName, string? Arguments, IReadOnlyList<string>? ArgumentList, string? WorkingDirectory)
{
    /// <summary>The arguments as the startup and timeout log lines show them.</summary>
    public string DescribeArguments() => Arguments ?? string.Join(' ', ArgumentList ?? []);
}
