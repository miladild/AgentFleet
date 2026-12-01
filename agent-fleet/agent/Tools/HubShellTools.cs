using System.Diagnostics;
using System.Text;

namespace AgentFleet;

/// <summary>
/// Direct, unsandboxed process execution on the hub's own machine - unlike
/// DockerSandboxExecutor, there is no container boundary here, and unlike the
/// Docker sandbox, output is not limited to a throwaway environment: a command run
/// here can affect any real file or state on this PC. Deliberately unrestricted (no
/// command allowlist, no approval gate) per the same explicit user choice already
/// made for the file tools and the sandbox's network access.
/// </summary>
internal static class HubShellTools
{
    private static readonly Encoding Utf8 = new UTF8Encoding(false);

    // How long a command that showed the stop line is let run on, so the rest of its output arrives, and how long ending its
    // process tree and reading what it printed may take. Ending a tree can be slow, so it has a limit of its own and is never waited on twice.
    private static readonly TimeSpan EarlyEndGrace = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan EarlyEndLimit = TimeSpan.FromSeconds(5);

    public static Task<string> RunGitCommandAsync(
        string repositoryPath,
        string arguments,
        HubShellOptions options,
        ILogger logger,
        CancellationToken cancellationToken) =>
        ExecuteAsync("git", arguments, null, repositoryPath, options, logger, cancellationToken);

    // The hub's own shell: cmd.exe on Windows, /bin/sh elsewhere. The command string goes to
    // the shell as one argument, so pipes, redirects and && behave as the user would expect.
    //
    // stopWhenLine: when given and it says true for a line the command prints (on either stream), the command is let run on for a
    // moment and then its whole process tree is ended, and what it printed so far is returned (see EndedEarlyText). It is not the
    // runner's time limit. Without it the command runs as it always has.
    public static Task<string> RunCommandAsync(
        string command,
        string? workingDirectory,
        HubShellOptions options,
        ILogger logger,
        CancellationToken cancellationToken,
        Func<string, bool>? stopWhenLine = null) =>
        OperatingSystem.IsWindows()
            ? ExecuteAsync("cmd.exe", $"/c {command}", null, workingDirectory, options, logger, cancellationToken, stopWhenLine)
            : ExecuteAsync("/bin/sh", null, ["-c", command], workingDirectory, options, logger, cancellationToken, stopWhenLine);

    private static async Task<string> ExecuteAsync(
        string fileName,
        string? arguments,
        IReadOnlyList<string>? argumentList,
        string? workingDirectory,
        HubShellOptions options,
        ILogger logger,
        CancellationToken cancellationToken,
        Func<string, bool>? stopWhenLine = null)
    {
        using var process = new Process { StartInfo = CreateStartInfo(fileName, arguments, argumentList, workingDirectory), EnableRaisingEvents = true };
        var run = new CommandRun(process, new StringBuilder(), new StringBuilder(), new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        AttachOutputCollectors(process, run.Stdout, run.Stderr, stopWhenLine, run.StopLineSeen);

        string? startError = TryStartProcess(process, fileName);
        if (startError is not null)
        {
            return startError;
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return await WaitForResultAsync(run, fileName, arguments, argumentList, options, logger, cancellationToken, stopWhenLine);
    }

    // A started process with the buffers its output is collected into, and the signal that its stop line was printed.
    private sealed record CommandRun(Process Process, StringBuilder Stdout, StringBuilder Stderr, TaskCompletionSource StopLineSeen);

    private static async Task<string> WaitForResultAsync(
        CommandRun run,
        string fileName,
        string? arguments,
        IReadOnlyList<string>? argumentList,
        HubShellOptions options,
        ILogger logger,
        CancellationToken cancellationToken,
        Func<string, bool>? stopWhenLine)
    {
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(options.ExecutionTimeout);

        bool endedEarly;
        try
        {
            endedEarly = await WaitForExitOrStopLineAsync(run, stopWhenLine, timeoutSource);
        }
        catch (OperationCanceledException) when (timeoutSource.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return KillAndReportTimeout(run.Process, fileName, arguments, argumentList, options, logger, run.Stdout, run.Stderr);
        }

        return endedEarly
            ? await EndEarlyAsync(run, fileName, arguments, argumentList, logger)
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

    private static async Task<string> EndEarlyAsync(
        CommandRun run,
        string fileName,
        string? arguments,
        IReadOnlyList<string>? argumentList,
        ILogger logger)
    {
        logger.LogInformation("Command '{FileName} {Arguments}' showed its stop line; ending it.",
            fileName, DescribeArguments(arguments, argumentList));
        await EndProcessTreeAsync(run.Process);
        return EndedEarlyResult(run.Stdout, run.Stderr);
    }

    private static ProcessStartInfo CreateStartInfo(string fileName, string? arguments, IReadOnlyList<string>? argumentList, string? workingDirectory)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            WorkingDirectory = string.IsNullOrWhiteSpace(workingDirectory) ? Environment.CurrentDirectory : workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            // Node, npm, git and dotnet write UTF-8; read with the console's code page, node's test marks came back
            // as "Γ£û" instead of "✖" and a model had to guess which tests failed.
            StandardOutputEncoding = Utf8,
            StandardErrorEncoding = Utf8,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        if (argumentList is not null)
        {
            foreach (string argument in argumentList)
            {
                startInfo.ArgumentList.Add(argument);
            }
        }
        else
        {
            startInfo.Arguments = arguments ?? string.Empty;
        }

        return startInfo;
    }

    private static void AttachOutputCollectors(
        Process process,
        StringBuilder stdout,
        StringBuilder stderr,
        Func<string, bool>? stopWhenLine,
        TaskCompletionSource stopLineSeen)
    {
        void Collect(StringBuilder into, string? line)
        {
            if (line is null)
            {
                return;
            }

            lock (into)
            {
                into.AppendLine(line);
            }

            if (stopWhenLine is not null && stopWhenLine(line))
            {
                stopLineSeen.TrySetResult();
            }
        }

        process.OutputDataReceived += (_, e) => Collect(stdout, e.Data);
        process.ErrorDataReceived += (_, e) => Collect(stderr, e.Data);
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
        string fileName,
        string? arguments,
        IReadOnlyList<string>? argumentList,
        HubShellOptions options,
        ILogger logger,
        StringBuilder stdout,
        StringBuilder stderr)
    {
        logger.LogWarning("Command '{FileName} {Arguments}' exceeded {Timeout}s; killing it.",
            fileName, DescribeArguments(arguments, argumentList), options.ExecutionTimeout.TotalSeconds);
        TryKill(process);
        return $"Error: command exceeded the {options.ExecutionTimeout.TotalSeconds}s timeout and was killed.\n" +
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

    private static string DescribeArguments(string? arguments, IReadOnlyList<string>? argumentList) =>
        arguments ?? string.Join(' ', argumentList ?? []);

    // What a command that was ended because it showed its stop line returns: its output so far, laid out like the text for a command
    // killed at the time limit but with a first line of its own, so it is never read as a time limit.
    internal static string EndedEarlyText(string stdout, string stderr) =>
        "Error: the command was ended early because it showed a stop line (see the output below).\n" +
        $"--- partial stdout ---\n{stdout}\n--- partial stderr ---\n{stderr}";

    // Ends the process tree and gives the output readers a moment to deliver what was already printed. Both are limited, and a tree
    // that is slow to end does not hold the result up.
    private static async Task EndProcessTreeAsync(Process process)
    {
        try
        {
            await Task.Run(() => TryKill(process)).WaitAsync(EarlyEndLimit);
            using var limit = new CancellationTokenSource(EarlyEndLimit);
            await process.WaitForExitAsync(limit.Token);
        }
        catch (Exception exception) when (exception is TimeoutException or OperationCanceledException)
        {
            // The tree did not end in time: what was printed is returned anyway.
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception)
        {
            // Best-effort - the process may have already exited between the timeout
            // firing and this call.
        }
    }
}
