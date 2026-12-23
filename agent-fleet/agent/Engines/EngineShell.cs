using System.Diagnostics;
using System.Text;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace AgentFleet;

/// <summary>Runs the fixed scripts of <see cref="EngineScripts"/> on one machine and copies release files to it. Faked in tests.</summary>
internal interface IEngineShell : IDisposable
{
    /// <summary>Runs one script. An exit code of -1 means it did not finish within the limit.</summary>
    Task<RemoteResult> RunAsync(string script, TimeSpan limit, CancellationToken cancellationToken);

    /// <summary>
    /// Puts a file from this computer into a folder of the machine, relative to the account's home folder with forward slashes,
    /// and reports how many bytes are there so far. The file on this computer may be gone afterwards.
    /// </summary>
    Task SendAsync(string localFile, string remoteFolder, Action<long> progress, CancellationToken cancellationToken);
}

/// <summary>Opens a shell on this computer or on another machine. Faked in tests.</summary>
internal interface IEngineShellFactory
{
    /// <summary>True when the backend runs as a Windows service, whose account's folders are not the person's.</summary>
    bool IsWindowsService { get; }

    /// <summary>Opens a shell on this computer.</summary>
    IEngineShell OpenLocal();

    /// <summary>Signs in to a machine with its SSH workspace account. Throws when it does not answer or the account is not a limited one.</summary>
    Task<IEngineShell> OpenRemoteAsync(string machine, FleetWorkerWorkspaceConfig workspace, CancellationToken cancellationToken);
}

/// <summary>The real shells. Other machines go through <see cref="WorkerConnection"/>, with its pinned host key and its check for a limited account.</summary>
internal sealed class EngineShellFactory : IEngineShellFactory
{
    /// <inheritdoc/>
    public bool IsWindowsService => new WindowsOllamaHost().IsWindowsService;

    /// <inheritdoc/>
    public IEngineShell OpenLocal() => new LocalEngineShell();

    /// <inheritdoc/>
    public async Task<IEngineShell> OpenRemoteAsync(string machine, FleetWorkerWorkspaceConfig workspace, CancellationToken cancellationToken)
    {
        var connection = new WorkerConnection(machine, workspace, EngineScripts.Short);
        try
        {
            await Task.Run(connection.Connect, cancellationToken);
            return new SshEngineShell(connection, WorkerPathRules.IsWindowsPlatform(workspace.Platform));
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>
    /// The script as one PowerShell argument. Encoding it keeps every quote and line break as written, whatever shell the SSH
    /// server starts, but that shell takes at most 8191 characters, so the scripts must stay short.
    /// </summary>
    internal static string Encode(string script) => Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
}

/// <summary>Runs the scripts as processes of the fleet's own account on this computer.</summary>
internal sealed class LocalEngineShell : IEngineShell
{
    /// <inheritdoc/>
    public async Task<RemoteResult> RunAsync(string script, TimeSpan limit, CancellationToken cancellationToken)
    {
        ProcessStartInfo start = OperatingSystem.IsWindows()
            ? ProcessTools.NewStartInfo(
                Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
                ["-NoProfile", "-NonInteractive", "-EncodedCommand", EngineShellFactory.Encode(script)])
            : ProcessTools.NewStartInfo("/bin/sh", ["-c", script]);

        // A module path set by a newer PowerShell breaks this one. The fleet's own settings can hold keys the engines do not need.
        start.Environment.Remove("PSModulePath");
        foreach (string name in start.Environment.Keys.Where(name => name.StartsWith("FLEET_", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            start.Environment.Remove(name);
        }

        using Process process = Process.Start(start) ?? throw new InvalidOperationException("The system's shell could not be started.");
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stop.CancelAfter(limit);
        Task<string> output = process.StandardOutput.ReadToEndAsync(stop.Token);
        Task<string> error = process.StandardError.ReadToEndAsync(stop.Token);
        try
        {
            await process.WaitForExitAsync(stop.Token);
            return new RemoteResult(process.ExitCode, (await output).Trim(), (await error).Trim());
        }
        catch (OperationCanceledException)
        {
            ProcessTools.KillTree(process);
            process.WaitForExit(10_000);
            cancellationToken.ThrowIfCancellationRequested();
            return new RemoteResult(-1, string.Empty, string.Empty);
        }
    }

    /// <inheritdoc/>
    public Task SendAsync(string localFile, string remoteFolder, Action<long> progress, CancellationToken cancellationToken) => Task.Run(() =>
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string target = Path.Combine([home, .. remoteFolder.Split('/'), Path.GetFileName(localFile)]);
        long size = new FileInfo(localFile).Length;
        File.Move(localFile, target);
        progress(size);
    }, cancellationToken);

    /// <inheritdoc/>
    public void Dispose()
    {
    }
}

/// <summary>Runs the scripts over the machine's SSH workspace connection.</summary>
internal sealed class SshEngineShell(WorkerConnection connection, bool windows) : IEngineShell
{
    /// <inheritdoc/>
    public async Task<RemoteResult> RunAsync(string script, TimeSpan limit, CancellationToken cancellationToken)
    {
        using SshCommand command = connection.Ssh!.CreateCommand(windows
            ? "powershell -NoProfile -NonInteractive -EncodedCommand " + EngineShellFactory.Encode(script)
            : $"sh -c '{script.Replace("'", "'\\''", StringComparison.Ordinal)}'");
        command.CommandTimeout = limit;
        try
        {
            await command.ExecuteAsync(cancellationToken);
            return new RemoteResult(command.ExitStatus ?? -1, command.Result.Trim(), command.Error.Trim());
        }
        catch (SshOperationTimeoutException)
        {
            return new RemoteResult(-1, string.Empty, string.Empty);
        }
    }

    /// <inheritdoc/>
    public Task SendAsync(string localFile, string remoteFolder, Action<long> progress, CancellationToken cancellationToken) => Task.Run(() =>
    {
        // The SFTP session starts in the account's home folder, so a relative path is enough on both systems.
        using var source = new WatchedFile(localFile, progress, cancellationToken);
        connection.Sftp!.UploadFile(source, $"{remoteFolder}/{Path.GetFileName(localFile)}", canOverride: true);
    }, cancellationToken);

    /// <inheritdoc/>
    public void Dispose() => connection.Dispose();

    // SSH.NET reads the file on the calling thread, so its reads are the place to report progress and to stop.
    private sealed class WatchedFile(string path, Action<long> progress, CancellationToken cancellationToken)
        : FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)
    {
        public override int Read(byte[] array, int offset, int count) => Seen(base.Read(array, offset, count));

        public override int Read(Span<byte> buffer) => Seen(base.Read(buffer));

        private int Seen(int read)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress(Position);
            return read;
        }
    }
}
