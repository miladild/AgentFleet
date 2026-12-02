using System.Diagnostics;

namespace AgentFleet;

/// <summary>Runs a small command and waits for it, for checks such as "is git installed".</summary>
internal static class QuickProcess
{
    /// <summary>The exit code and the trimmed output of a finished run; ExitCode is -1 when the run was stopped for taking too long.</summary>
    public sealed record Result(int ExitCode, string Output, string Error, bool TimedOut);

    /// <summary>Starts the program, waits for it up to the timeout, and returns what it printed.</summary>
    /// <param name="fileName">The program to start.</param>
    /// <param name="arguments">Arguments passed one by one.</param>
    /// <param name="timeout">How long to wait before the process tree is stopped.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <param name="workingDirectory">The folder to start in; null keeps the current folder.</param>
    /// <returns>Null when the program could not be started at all (usually: it is not installed).</returns>
    public static async Task<Result?> RunAsync(
        string fileName,
        IEnumerable<string> arguments,
        TimeSpan timeout,
        CancellationToken cancellationToken = default,
        string? workingDirectory = null)
    {
        Process? process = StartProcess(fileName, arguments, workingDirectory);
        if (process is null)
        {
            return null;
        }

        using (process)
        {
            return await WaitForResultAsync(process, timeout, cancellationToken);
        }
    }

    private static Process? StartProcess(string fileName, IEnumerable<string> arguments, string? workingDirectory)
    {
        ProcessStartInfo startInfo = ProcessTools.NewStartInfo(fileName, arguments, workingDirectory);
        try
        {
            return Process.Start(startInfo) ?? throw new InvalidOperationException();
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            return null;
        }
    }

    private static async Task<Result> WaitForResultAsync(Process process, TimeSpan timeout, CancellationToken cancellationToken)
    {
        Task<string> output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        Task<string> error = process.StandardError.ReadToEndAsync(cancellationToken);
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(timeoutSource.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            ProcessTools.KillTree(process);
            return new Result(-1, string.Empty, string.Empty, TimedOut: true);
        }

        return new Result(process.ExitCode, (await output).Trim(), (await error).Trim(), TimedOut: false);
    }

    /// <summary>The full path of a program on PATH, or null. On Windows .exe and .cmd are tried.</summary>
    public static string? FindOnPath(string name)
    {
        string[] candidates = OperatingSystem.IsWindows() ? [$"{name}.exe", $"{name}.cmd", $"{name}.bat"] : [name];
        foreach (string directory in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (string candidate in candidates)
            {
                try
                {
                    string path = Path.Combine(directory.Trim('"'), candidate);
                    if (File.Exists(path))
                    {
                        return path;
                    }
                }
                catch (ArgumentException)
                {
                    // A malformed PATH entry.
                }
            }
        }

        return null;
    }
}
