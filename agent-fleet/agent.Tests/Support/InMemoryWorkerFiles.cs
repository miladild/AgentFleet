namespace AgentFleet.Tests;

/// <summary>
/// The worker's file layer kept in memory: files are a path-to-text map, every write is recorded, and a remote command is
/// answered by the function the test sets (or refused, as the real in-memory layer does, when none is set).
/// </summary>
internal sealed class InMemoryWorkerFiles : IWorkerWorkspaceFileAccess
{
    /// <summary>The files by full path.</summary>
    public Dictionary<string, string> Files { get; } = new(StringComparer.Ordinal);

    /// <summary>The path of every write, oldest first.</summary>
    public List<string> Writes { get; } = [];

    /// <summary>The remote commands the session ran, oldest first.</summary>
    public List<string> RemoteCommands { get; } = [];

    /// <summary>What a remote command prints; when null, running a command throws as the default file layer does.</summary>
    public Func<string, string>? Remote { get; set; }

    /// <inheritdoc />
    public bool Exists(string path) => Files.ContainsKey(path);

    /// <inheritdoc />
    public Task<string> ReadTextAsync(string path, CancellationToken cancellationToken) => Task.FromResult(Files[path]);

    /// <inheritdoc />
    public void CreateDirectoryTree(string path) { }

    /// <inheritdoc />
    public Task WriteTextAsync(string path, string content, CancellationToken cancellationToken)
    {
        Writes.Add(path);
        Files[path] = content;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<string> RunRemoteAsync(string command, CancellationToken cancellationToken)
    {
        if (Remote is null)
        {
            throw new NotSupportedException("The in-memory file layer cannot run a command.");
        }

        RemoteCommands.Add(command);
        return Task.FromResult(Remote(command));
    }
}
