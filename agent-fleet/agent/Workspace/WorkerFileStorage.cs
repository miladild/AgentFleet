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
    public bool NamesIgnoreCase => setup.Connection.NamesIgnoreCase;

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
            // A plain SFTP rename does not replace a file, so the one in the way (a file, never a folder) is replaced without ever
            // being deleted before the new one is in place.
            if (replaceFile) Replace(from, to, new SftpRenames(setup.Connection.Sftp!));
            else setup.Connection.Sftp!.RenameFile(from, to);
        }
        catch (SftpException exception)
        {
            throw new IOException(exception.Message, exception);
        }
    }

    /// <summary>
    /// Replaces the file at <paramref name="to"/> with the one at <paramref name="from"/> so that a failure never loses the old
    /// file: in one step where the server offers the POSIX rename, otherwise by moving the old file aside, moving the new one in,
    /// and putting the old one back if that fails. A failure throws.
    /// </summary>
    internal static void Replace(string from, string to, IWorkerRenames remote)
    {
        try
        {
            remote.PosixRename(from, to);
            return;
        }
        catch (NotSupportedException)
        {
            // The server lacks the POSIX rename; a plain SFTP rename does not replace a file, so the old one steps aside first.
        }

        string aside = $"{to}.replaced-{Guid.NewGuid():N}";
        remote.Rename(to, aside);
        try
        {
            remote.Rename(from, to);
        }
        catch
        {
            remote.Rename(aside, to);
            throw;
        }

        try
        {
            remote.Delete(aside);
        }
        catch (Exception exception) when (exception is SftpException or IOException)
        {
            // The move is done; the old copy left beside it is harmless and not worth reporting the move as failed.
        }
    }

    // The worker's SFTP connection as the replace sees it.
    private sealed class SftpRenames(Renci.SshNet.SftpClient sftp) : IWorkerRenames
    {
        public void PosixRename(string from, string to) => sftp.RenameFile(from, to, isPosix: true);

        public void Rename(string from, string to) => sftp.RenameFile(from, to);

        public void Delete(string path) => sftp.DeleteFile(path);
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
                    .Select(item => new FileToolEntry(item.Name, WorkerPathRules.ChildPath(directory, item.Name), item.IsDirectory, item.IsSymbolicLink)),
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

/// <summary>The renames and the delete a worker's file replace is made of.</summary>
internal interface IWorkerRenames
{
    /// <summary>Renames a file over an existing one in one step; throws <see cref="NotSupportedException"/> when the server cannot.</summary>
    void PosixRename(string from, string to);

    /// <summary>Renames a file to a path where nothing is.</summary>
    void Rename(string from, string to);

    /// <summary>Deletes a file.</summary>
    void Delete(string path);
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
