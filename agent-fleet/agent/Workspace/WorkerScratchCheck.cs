using System.Diagnostics;
using static AgentFleet.WorkerPathRules;
using static AgentFleet.WorkerShellCommands;

namespace AgentFleet;

/// <summary>
/// Runs a check command in a throwaway copy of the worker's project, with the step's own file contents laid over it, and deletes the copy afterwards.
/// </summary>
internal sealed class WorkerScratchCheck(WorkerSessionSetup setup, WorkerConnection connection, WorkerRemoteFiles files, WorkerStagedState state)
{
    private string Platform => setup.Config.Platform;

    /// <summary>
    /// Runs a check command in a throwaway copy of the worker's project, with the given file contents laid over it. The copy is deleted afterwards, so the project itself is left as it was.
    /// </summary>
    public async Task<FailFirstCheckResult> RunAsync(
        IReadOnlyDictionary<string, byte[]?> overlay, string command, CancellationToken cancellationToken)
    {
        if (ScratchCommandPolicy.CommandRefusal(command) is { } refusal)
            throw new WorkerPathRefusedException(refusal);
        string scratch = ScratchPath(state.RemoteRoot);
        try
        {
            await RunRemoteRawAsync(BuildScratchCopyCommand(Platform, state.RemoteRoot, scratch), cancellationToken);
            await WriteScratchOverlayAsync(scratch, overlay, cancellationToken);
            return await RunCommandInScratchAsync(scratch, command, cancellationToken);
        }
        finally
        {
            try { await RunRemoteRawAsync(BuildScratchDeleteCommand(Platform, scratch), CancellationToken.None); }
            catch { }
        }
    }

    private Task RunRemoteRawAsync(string commandText, CancellationToken cancellationToken) =>
        connection.RunRawAsync(commandText, "Could not prepare the worker scratch copy.", cancellationToken);

    // A file with no bytes is removed from the scratch copy, so the check sees the step's own view of the project.
    private async Task WriteScratchOverlayAsync(string scratch, IReadOnlyDictionary<string, byte[]?> overlay, CancellationToken cancellationToken)
    {
        foreach ((string relative, byte[]? bytes) in overlay)
        {
            string path = JoinRemote(scratch, files.LocalRelativePath(relative));
            if (bytes is null)
            {
                if (connection.Sftp!.Exists(path)) connection.Sftp.DeleteFile(path);
                continue;
            }
            files.CreateDirectoryTree(Parent(path));
            using var output = connection.Sftp!.Open(path, FileMode.Create, FileAccess.Write);
            await output.WriteAsync(bytes, cancellationToken);
        }
    }

    private async Task<FailFirstCheckResult> RunCommandInScratchAsync(string scratch, string command, CancellationToken cancellationToken)
    {
        string remote = InDirectory(Platform, scratch, command);
        var timer = Stopwatch.StartNew();
        (int? exitStatus, string outputText) = await connection.RunStepCommandAsync(state.RemoteRoot, remote, cancellationToken);
        timer.Stop();
        // The end of a long output is kept: that is where a failing check prints its result.
        return new FailFirstCheckResult(exitStatus ?? -1, outputText.Length <= 20_000 ? outputText : outputText[^20_000..], timer.Elapsed.TotalSeconds);
    }
}
