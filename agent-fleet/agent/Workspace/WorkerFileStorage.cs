using Renci.SshNet.Common;
using static AgentFleet.WorkerPathRules;

namespace AgentFleet;

/// <summary>
/// A worker's staged project as the file tools reach it, over SFTP (or the in-memory layer a test supplies). Every path is
/// confined to the project and may not pass through a link; a reply names the path the model gave and the machine. Asynchronous
/// tools hold the session's gate, and listing and searching hold the SFTP connection, as the rest of the session does.
/// </summary>
internal sealed class WorkerFileStorage(WorkerFileStorageSetup setup) : IFileToolStorage
{
    private static readonly IDisposable Nothing = new Held(() => { });

    private WorkerRemoteFiles Files => setup.Files;

    /// <inheritdoc />
    public string Place => $" in worker workspace {setup.Machine}";

    /// <inheritdoc />
    public string Resolve(string? path) => Files.ResolveRemotePath(path);

    /// <inheritdoc />
    public string Show(string? given, string resolved) => string.IsNullOrWhiteSpace(given) ? "." : given;

    /// <inheritdoc />
    public string? RefuseChange(string path) => setup.RefuseChange(path);

    /// <inheritdoc />
    public string? RefuseRemoval(string path) => setup.RefuseRemoval(path);

    /// <inheritdoc />
    public void Audit(string tool) => setup.Audit(tool);

    /// <inheritdoc />
    public async Task<IDisposable> EnterAsync(CancellationToken cancellationToken)
    {
        await setup.Gate.WaitAsync(cancellationToken);
        return new Held(() => setup.Gate.Release());
    }

    /// <inheritdoc />
    public IDisposable Enter()
    {
        if (Files.InMemoryLayer is not null) return Nothing;
        object connection = setup.Connection.Sftp!;
        Monitor.Enter(connection);
        return new Held(() => Monitor.Exit(connection));
    }

    /// <inheritdoc />
    public bool FileExists(string resolved)
    {
        if (Files.InMemoryLayer is { } layer) return layer.Exists(resolved);
        return setup.Connection.Sftp!.Exists(resolved) && !setup.Connection.Sftp.GetAttributes(resolved).IsDirectory;
    }

    /// <inheritdoc />
    public bool DirectoryExists(string resolved) =>
        Files.InMemoryLayer is null && setup.Connection.Sftp!.Exists(resolved) && setup.Connection.Sftp.GetAttributes(resolved).IsDirectory;

    /// <inheritdoc />
    public Task<byte[]?> ReadBytesAsync(string resolved, CancellationToken cancellationToken) => Files.ReadRemoteBytesAsync(resolved, cancellationToken);

    /// <inheritdoc />
    public Task WriteBytesAsync(string resolved, byte[] contents, CancellationToken cancellationToken) =>
        Files.WriteRemoteBytesAsync(resolved, contents, cancellationToken);

    /// <inheritdoc />
    public void Move(string from, string to, bool replaceFile)
    {
        if (Files.InMemoryLayer is not null) throw new NotSupportedException("The in-memory file layer cannot move a file.");
        try
        {
            Files.CreateDirectoryTree(Parent(to));
            // An SFTP rename does not replace a file, so the one in the way (a file, never a folder) is removed first.
            if (replaceFile) setup.Connection.Sftp!.DeleteFile(to);
            setup.Connection.Sftp!.RenameFile(from, to);
        }
        catch (SftpException exception)
        {
            throw new IOException(exception.Message, exception);
        }
    }

    /// <inheritdoc />
    public void Delete(string resolved, bool isDirectory)
    {
        if (Files.InMemoryLayer is not null) throw new NotSupportedException("The in-memory file layer cannot delete a file.");
        try
        {
            if (isDirectory) setup.Connection.Sftp!.DeleteDirectory(resolved);
            else setup.Connection.Sftp!.DeleteFile(resolved);
        }
        catch (SftpException exception)
        {
            throw new IOException(exception.Message, exception);
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<FileToolEntry>? List(string directory)
    {
        try
        {
            return
            [
                .. setup.Connection.Sftp!.ListDirectory(directory).Where(item => item.Name is not ("." or ".."))
                    .Select(item => new FileToolEntry(item.Name, item.FullName, item.IsDirectory, item.IsSymbolicLink)),
            ];
        }
        catch (Exception exception) when (exception is IOException or SftpException)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public byte[]? ReadSmallFile(string file, long maxBytes)
    {
        try
        {
            if (setup.Connection.Sftp!.GetAttributes(file).Size > maxBytes) return null;
            using var content = new MemoryStream();
            setup.Connection.Sftp.DownloadFile(file, content);
            return content.ToArray();
        }
        catch (Exception exception) when (exception is IOException or SftpException)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public string Relative(string root, string file) => RelativeRemote(root, file);

    /// <inheritdoc />
    public bool IsVisible(string root, string file) => AllowedRelative(RelativeRemote(setup.State.RemoteRoot, file));

    private sealed class Held(Action release) : IDisposable
    {
        public void Dispose() => release();
    }
}

/// <summary>
/// What the worker's file storage works with: the session's machine, connection, file layer and gate, the staged project on
/// the worker, the session's frozen-file refusals (for a write or an edit, and for a move or a delete) and its audit log.
/// </summary>
internal sealed record WorkerFileStorageSetup(
    string Machine,
    WorkerStagedState State,
    WorkerConnection Connection,
    WorkerRemoteFiles Files,
    SemaphoreSlim Gate,
    Func<string, string?> RefuseChange,
    Func<string, string?> RefuseRemoval,
    Action<string> Audit);
