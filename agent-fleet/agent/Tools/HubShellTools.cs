using System.Diagnostics;
using System.Text;

namespace AgentFleet;

/// <summary>
/// Direct, unsandboxed process execution on the hub's own machine. There is no container boundary here, so a command
/// run here can change any real file or state on this PC. There is no command allowlist; the limits are the run time
/// limit and the operating-system permissions of the backend process.
/// </summary>
internal static class HubShellTools
{
    private static readonly Encoding Utf8 = new UTF8Encoding(false);

    // How long a command that showed the stop line is let run on, so the rest of its output arrives, and how long ending its
    // process tree and reading what it printed may take. Ending a tree can be slow, so it has a limit of its own and is never waited on twice.
    // node's test runner prints its summary (the pass and fail counts, the failing tests again) and its exit code only after the
    // marker, once the file's process has ended. On a busy machine that can take longer than a few hundred milliseconds, and ending
    // the tree then cuts the summary and the exit code off. A command that does end by itself stops the wait at once, so the longer grace
    // only costs time when something really keeps the tree alive.
    private static readonly TimeSpan EarlyEndGrace = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan EarlyEndLimit = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Runs a git command in the repository folder, with the same time limit, output handling and temp folder as the shell tool
    /// (a git hook the project carries runs its own commands).
    /// </summary>
    public static Task<string> RunGitCommandAsync(
        string repositoryPath,
        string arguments,
        HubShellOptions options,
        ILogger logger,
        CancellationToken cancellationToken) =>
        WithTempFolderAsync(tempFolder => ExecuteAsync(
            new HubShellCommand("git", arguments, null, repositoryPath, tempFolder), new HubShellSettings(options, logger), cancellationToken));

    /// <summary>
    /// Runs a command line in the hub's own shell (cmd.exe on Windows, /bin/sh elsewhere) and returns its exit code and
    /// output. The command string goes to the shell as one argument, so pipes, redirects and &amp;&amp; behave as the user
    /// expects. When stopWhenLine is given and it matches a line the command prints (on either stream), the command is
    /// let run on for a moment and then its whole process tree is ended, and what it printed so far is returned (see
    /// EndedEarlyText). That is separate from the run time limit. Without it the command runs to completion.
    /// While a temp scope is open the command gets a temp folder of its own (see <see cref="CommandTempFolders"/>), removed when it ends.
    /// </summary>
    public static Task<string> RunCommandAsync(
        string command,
        string? workingDirectory,
        HubShellSettings settings,
        CancellationToken cancellationToken,
        Func<string, bool>? stopWhenLine = null) =>
        WithTempFolderAsync(tempFolder => ExecuteAsync(
            OperatingSystem.IsWindows()
                ? new HubShellCommand("cmd.exe", $"/c {command}", null, workingDirectory, tempFolder)
                : new HubShellCommand("/bin/sh", null, ["-c", command], workingDirectory, tempFolder),
            settings, cancellationToken, stopWhenLine));

    // Makes the command's own temp folder while a temp scope is open (null otherwise), runs it, and removes the folder afterwards.
    private static async Task<string> WithTempFolderAsync(Func<string?, Task<string>> run)
    {
        string? tempFolder;
        try
        {
            tempFolder = CommandTempFolders.CreateCommandFolder();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Never run a plan's command with the machine's own temp folder: a test that deletes its temp folder would delete that.
            return CommandTempFolders.FolderFailure(exception);
        }

        try
        {
            return await run(tempFolder);
        }
        finally
        {
            if (tempFolder is not null) CommandTempFolders.Remove(tempFolder);
        }
    }

    private static async Task<string> ExecuteAsync(
        HubShellCommand command,
        HubShellSettings settings,
        CancellationToken cancellationToken,
        Func<string, bool>? stopWhenLine = null)
    {
        using var process = new Process { StartInfo = CreateStartInfo(command), EnableRaisingEvents = true };
        var stopLineSeen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        OutputBuffers output = OutputBuffers.Attach(process, line =>
        {
            if (stopWhenLine is not null && stopWhenLine(line))
            {
                stopLineSeen.TrySetResult();
            }
        });
        var run = new CommandRun(process, output.Stdout, output.Stderr, stopLineSeen);

        string? startError = TryStartProcess(process, command.FileName);
        if (startError is not null)
        {
            return startError;
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return await WaitForResultAsync(run, command, settings, cancellationToken, stopWhenLine);
    }

    // A started process with the buffers its output is collected into, and the signal that its stop line was printed.
    private sealed record CommandRun(Process Process, StringBuilder Stdout, StringBuilder Stderr, TaskCompletionSource StopLineSeen);

    private static async Task<string> WaitForResultAsync(
        CommandRun run,
        HubShellCommand command,
        HubShellSettings settings,
        CancellationToken cancellationToken,
        Func<string, bool>? stopWhenLine)
    {
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(settings.Options.ExecutionTimeout);

        bool endedEarly;
        try
        {
            endedEarly = await WaitForExitOrStopLineAsync(run, stopWhenLine, timeoutSource);
        }
        catch (OperationCanceledException) when (timeoutSource.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return KillAndReportTimeout(run.Process, command, settings, run.Stdout, run.Stderr);
        }

        return endedEarly
            ? await EndEarlyAsync(run, command, settings)
            : CompletedResult(run.Process, run.Stdout, run.Stderr);
    }

    private static async Task<bool> WaitForExitOrStopLineAsync(CommandRun run, Func<string, bool>? stopWhenLine, CancellationTokenSource timeoutSource)
    {
        Task exited = run.Process.WaitForExitAsync(timeoutSource.Token);
        bool endedEarly = stopWhenLine is not null && await ShowedStopLineBeforeExitAsync(exited, run.StopLineSeen.Task, timeoutSource);
        if (!endedEarly)
        {
            await exited;
        }

        return endedEarly;
    }

    private static async Task<string> EndEarlyAsync(CommandRun run, HubShellCommand command, HubShellSettings settings)
    {
        settings.Logger.LogInformation("Command '{FileName} {Arguments}' showed its stop line; ending it.",
            command.FileName, command.DescribeArguments());
        await EndProcessTreeAsync(run.Process);
        return EndedEarlyResult(run.Stdout, run.Stderr);
    }

    /// <summary>
    /// How a command the model runs on the hub is started: no shell, no window, output read as UTF-8, its own temp folder when it has
    /// one, and without the engine key settings the backend holds in its environment.
    /// </summary>
    /// <param name="command">The command to start.</param>
    internal static ProcessStartInfo CreateStartInfo(HubShellCommand command)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = command.FileName,
            WorkingDirectory = string.IsNullOrWhiteSpace(command.WorkingDirectory) ? Environment.CurrentDirectory : command.WorkingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            // Node, npm, git and dotnet write UTF-8; read with the console's code page, node's test marks came back
            // as "Γ£û" instead of "✖" and a model had to guess which tests failed.
            StandardOutputEncoding = Utf8,
            StandardErrorEncoding = Utf8,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        if (command.ArgumentList is not null)
        {
            foreach (string argument in command.ArgumentList)
            {
                startInfo.ArgumentList.Add(argument);
            }
        }
        else
        {
            startInfo.Arguments = command.Arguments ?? string.Empty;
        }

        if (command.TempFolder is not null)
        {
            CommandTempFolders.Apply(startInfo, command.TempFolder);
        }

        NodeApi.RemoveKeys(startInfo.Environment);
        return startInfo;
    }

    // Returns the error text when the process could not start, or null when it did.
    private static string? TryStartProcess(Process process, string fileName)
    {
        try
        {
            process.Start();
            return null;
        }
        catch (Exception exception)
        {
            return $"Error: failed to start '{fileName}': {exception.Message}";
        }
    }

    // True when the stop line was printed while the command was still running and the command is then ended by hand. It may still
    // end by itself within the grace; the answer is false when it exits first or the runner's own limit comes first.
    private static async Task<bool> ShowedStopLineBeforeExitAsync(Task exited, Task stopLineSeen, CancellationTokenSource timeoutSource)
    {
        if (await Task.WhenAny(exited, stopLineSeen) != stopLineSeen || exited.IsCompleted)
        {
            return false;
        }

        try
        {
            await Task.WhenAny(exited, Task.Delay(EarlyEndGrace, timeoutSource.Token));
        }
        catch (OperationCanceledException)
        {
            // The runner's own limit came first: the wait below reports it.
        }

        return !exited.IsCompleted && !timeoutSource.IsCancellationRequested;
    }

    private static string KillAndReportTimeout(
        Process process,
        HubShellCommand command,
        HubShellSettings settings,
        StringBuilder stdout,
        StringBuilder stderr)
    {
        double timeoutSeconds = settings.Options.ExecutionTimeout.TotalSeconds;
        settings.Logger.LogWarning("Command '{FileName} {Arguments}' exceeded {Timeout}s; killing it.",
            command.FileName, command.DescribeArguments(), timeoutSeconds);
        ProcessTools.KillTree(process);
        return $"Error: command exceeded the {timeoutSeconds}s timeout and was killed.\n" +
               $"--- partial stdout ---\n{stdout}\n--- partial stderr ---\n{stderr}";
    }

    private static string EndedEarlyResult(StringBuilder stdout, StringBuilder stderr)
    {
        lock (stdout)
        {
            lock (stderr)
            {
                return EndedEarlyText(stdout.ToString(), stderr.ToString());
            }
        }
    }

    private static string CompletedResult(Process process, StringBuilder stdout, StringBuilder stderr)
    {
        string result = $"Exit code: {process.ExitCode}\n--- stdout ---\n{stdout}";
        if (stderr.Length > 0)
        {
            result += $"\n--- stderr ---\n{stderr}";
        }

        return result;
    }

    /// <summary>
    /// The text returned for a command that was ended because it printed its stop line: a first line of its own, so it is
    /// never read as a time limit, then the output printed so far.
    /// </summary>
    internal static string EndedEarlyText(string stdout, string stderr) =>
        "Error: the command was ended early because it showed a stop line (see the output below).\n" +
        $"--- partial stdout ---\n{stdout}\n--- partial stderr ---\n{stderr}";

    // Ends the process tree and gives the output readers a moment to deliver what was already printed. Both are limited, and a tree
    // that is slow to end does not hold the result up.
    private static async Task EndProcessTreeAsync(Process process)
    {
        try
        {
            await Task.Run(() => ProcessTools.KillTree(process)).WaitAsync(EarlyEndLimit);
            using var limit = new CancellationTokenSource(EarlyEndLimit);
            await process.WaitForExitAsync(limit.Token);
        }
        catch (Exception exception) when (exception is TimeoutException or OperationCanceledException)
        {
            // The tree did not end in time: what was printed is returned anyway.
        }
    }
}
