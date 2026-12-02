using System.Text;

namespace AgentFleet;

/// <summary>
/// Frozen test files that may not change, and the byte-level access the edit check uses.
/// </summary>
internal sealed partial class WorkerWorkspaceSession
{
    // Said to the model when a file tool is asked to change a test file that an accepted tests step fixed for the plan.
    /// <summary>
    /// The reply given when a file tool is asked to change a frozen test file.
    /// </summary>
    internal const string FrozenTestRefusal = FrozenTestFiles.RefusalMessage;

    /// <summary>
    /// The one rule for what a frozen test file is: the project-relative path, compared as the worker's platform names it.
    /// </summary>
    internal static bool IsFrozenFile(string relative, IReadOnlyList<PlanFrozenTestFile> frozen, string platform) =>
        FrozenTestFiles.Contains(frozen, relative, IsWindowsPlatform(platform));

    /// <summary>
    /// Puts back every frozen test file that the worker no longer holds as accepted: changed or deleted, typically by a command the model ran, which no file tool sees. Runs before each check. Returns the project-relative paths it put back.
    /// </summary>
    public async Task<IReadOnlyList<string>> RestoreFrozenTestsAsync(CancellationToken cancellationToken)
    {
        var restored = new List<string>();
        if (_frozenFiles.Count == 0) return restored;

        await _gate.WaitAsync(cancellationToken);
        try
        {
            foreach (PlanFrozenTestFile frozen in _frozenFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (await RestoreFrozenTestIfChangedAsync(frozen, cancellationToken)) restored.Add(frozen.Path);
            }

            return restored;
        }
        finally
        {
            _gate.Release();
        }
    }

    // Returns false when the worker already holds the accepted copy, and true after putting the hub copy back on the worker.
    private async Task<bool> RestoreFrozenTestIfChangedAsync(PlanFrozenTestFile frozen, CancellationToken cancellationToken)
    {
        string remote = JoinRemote(RemoteRoot, frozen.Path);
        EnsureNoLinkComponents(remote);
        byte[]? current = await ReadRemoteBytesAsync(remote, cancellationToken);
        if (current is not null && string.Equals(HashBytes(current), frozen.Sha256, StringComparison.OrdinalIgnoreCase)) return false;

        // The hub copy is the one the tests step was accepted with. It is checked here too: a copy that no longer matches
        // must never be written to the worker.
        string local = SafeHubPath(frozen.Path);
        if (!File.Exists(local))
            throw new IOException($"Frozen test file {frozen.Path} is missing from the hub copy, so it cannot be put back on {Machine}.");
        byte[] hubBytes = await File.ReadAllBytesAsync(local, cancellationToken);
        if (!string.Equals(HashBytes(hubBytes), frozen.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new IOException($"Frozen test file {frozen.Path} on the hub copy no longer matches the accepted test, so it cannot be put back on {Machine}.");
        if (_fileAccess is not null)
        {
            await WriteRemoteFileAsync(remote, Encoding.UTF8.GetString(hubBytes), cancellationToken);
        }
        else
        {
            CreateDirectoryTree(Parent(remote));
            UploadHubFile(local, remote);
        }

        return true;
    }

    private bool IsFrozen(string relative) => IsFrozenFile(relative, _frozenFiles, _config.Platform);

    // A frozen test file is fixed for the rest of the plan, so a file tool refuses to change it under any of the paths given.
    // Paths are compared in project-relative form. A move or a delete also refuses a path that holds a frozen file, since it would
    // carry that file away or replace it. On a Windows worker a short (8.3) name is refused too: it cannot be matched by name.
    private string? FrozenRefusal(bool covering, params string[] paths)
    {
        if (_frozenFiles.Count == 0) return null;
        bool windowsNames = IsWindowsPlatform(_config.Platform);
        foreach (string path in paths)
        {
            string relative;
            try
            {
                relative = WorkerWorkspacePath.RelativeToProject(path, _hubRoot, RemoteRoot);
            }
            catch (WorkerPathRefusedException)
            {
                // The path is outside the project; ResolveRemotePath reports that itself.
                continue;
            }

            if (windowsNames && FrozenTestFiles.HasShortName(relative)) return FrozenTestFiles.ShortNameRefusal;
            bool hit = covering ? FrozenTestFiles.Covers(_frozenFiles, relative, windowsNames) : FrozenTestFiles.Contains(_frozenFiles, relative, windowsNames);
            if (hit) return FrozenTestRefusal;
        }

        return null;
    }

    private async Task<byte[]?> ReadRemoteBytesAsync(string path, CancellationToken cancellationToken)
    {
        if (!RemoteFileExists(path)) return null;
        if (_fileAccess is not null) return Encoding.UTF8.GetBytes(await _fileAccess.ReadTextAsync(path, cancellationToken));

        using var content = new MemoryStream();
        _sftp!.DownloadFile(path, content);
        return content.ToArray();
    }

    /// <summary>
    /// The edit check reads and writes the bytes of a file exactly as the file tools would reach it: the same path resolution and refusals, and no text decoding, so a byte order mark and the line breaks come back as they went in.
    /// </summary>
    public async Task<byte[]?> ReadBytesAsync(string path, CancellationToken cancellationToken)
    {
        string remote = CheckedRemotePath(path);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            return await ReadRemoteBytesAsync(remote, cancellationToken);
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// Writes the exact bytes of a file for the edit check, under the same refusals as the file tools. Null contents delete the file.
    /// </summary>
    public async Task WriteBytesAsync(string path, byte[]? contents, CancellationToken cancellationToken)
    {
        string remote = CheckedRemotePath(path);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (contents is null)
            {
                DeleteRemoteFile(remote);
                return;
            }

            if (_fileAccess is not null)
            {
                _fileAccess.CreateDirectoryTree(Parent(remote));
                await _fileAccess.WriteTextAsync(remote, Encoding.UTF8.GetString(contents), cancellationToken);
                return;
            }

            CreateDirectoryTree(Parent(remote));
            using var output = _sftp!.Open(remote, FileMode.Create, FileAccess.Write);
            await output.WriteAsync(contents, cancellationToken);
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// One key per file: the resolved remote path, lower-cased on a Windows worker, where the same name can be spelled two ways.
    /// </summary>
    public string Canonical(string path)
    {
        string remote = ResolveRemotePath(path);
        return IsWindowsPlatform(_config.Platform) ? remote.ToLowerInvariant() : remote;
    }

    // The refusals the file tools apply, and the sync's rule for which files belong to the project at all. A path refused here
    // throws, so the edit check switches itself off rather than write to it.
    private string CheckedRemotePath(string path)
    {
        string relative = WorkerWorkspacePath.RelativeToProject(path, _hubRoot, RemoteRoot);
        if (!AllowedRelative(relative)) throw new WorkerPathRefusedException($"The edit check does not read or write {path}.");
        if (FrozenRefusal(covering: false, path) is { } frozenRefusal) throw new WorkerPathRefusedException(frozenRefusal);
        return ResolveRemotePath(path);
    }

    private void DeleteRemoteFile(string remote)
    {
        if (!RemoteFileExists(remote)) return;
        if (_fileAccess is not null) throw new NotSupportedException("The in-memory file layer cannot delete a file.");
        _sftp!.DeleteFile(remote);
    }
}
