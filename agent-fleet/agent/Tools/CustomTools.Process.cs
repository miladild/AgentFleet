using System.Diagnostics;
using System.Text;

namespace AgentFleet;

/// <summary>
/// Runs a custom tool as a child process, waits for it to exit or kills it at its time limit, and formats its
/// exit code and output for the model.
/// </summary>
internal static partial class CustomToolRunner
{
    // Sets how the process is started. A Windows batch file (npm, npx, yarn are .cmd files) is always run by cmd.exe, which would read & | < > ^ %
    // in an argument as its own syntax. Those characters are refused for batch files, and every argument is quoted.
    // Returns the refusal message for an unsafe argument, or null when the process can be started.
    private static string? ConfigureStartInfo(ProcessStartInfo startInfo, string resolved, IReadOnlyList<string> arguments)
    {
        if (OperatingSystem.IsWindows() && Path.GetExtension(resolved).ToLowerInvariant() is ".cmd" or ".bat")
        {
            if (arguments.FirstOrDefault(argument => argument.IndexOfAny(['"', '%', '!', '&', '|', '<', '>', '^', '\r', '\n']) >= 0) is { } unsafeValue)
            {
                return $"Error: {Path.GetFileName(resolved)} is a batch file, so a value may not contain \" % ! & | < > ^ or line breaks ({Clip(unsafeValue, 80)}).";
            }

            startInfo.FileName = "cmd.exe";
            startInfo.Arguments = "/d /s /c \"" + string.Join(' ', new[] { resolved }.Concat(arguments).Select(part => $"\"{part}\"")) + "\"";
        }
        else
        {
            startInfo.FileName = resolved;
            foreach (string argument in arguments)
            {
                startInfo.ArgumentList.Add(argument);
            }
        }

        return null;
    }

    private static async Task<CustomToolResult> WaitForToolExitAsync(
        ToolProcess started,
        TimeSpan timeout,
        CancellationToken cancellationToken,
        Stopwatch stopwatch)
    {
        using Process process = started.Process;
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(timeoutSource.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            ProcessTools.KillTree(process);
            return new CustomToolResult(false,
                $"Error: it did not finish within {timeout.TotalSeconds:0} seconds and was stopped.\n{Format(null, started.Stdout, started.Stderr)}", stopwatch.ElapsedMilliseconds);
        }

        process.WaitForExit(); // Flushes the last output lines.
        return new CustomToolResult(process.ExitCode == 0, Format(process.ExitCode, started.Stdout, started.Stderr), stopwatch.ElapsedMilliseconds);
    }

    private static string Format(int? exitCode, StringBuilder stdout, StringBuilder stderr)
    {
        string output;
        lock (stdout)
        {
            output = stdout.ToString();
        }

        string errors;
        lock (stderr)
        {
            errors = stderr.ToString();
        }

        string text = (exitCode is null ? string.Empty : $"Exit code: {exitCode}\n") + $"--- stdout ---\n{output}" +
                      (errors.Length > 0 ? $"\n--- stderr ---\n{errors}" : string.Empty);
        // The end of a build or test run is where the summary is, so keep the start and the end.
        return text.Length <= MaxOutputCharacters
            ? text
            : text[..(MaxOutputCharacters / 3)] + $"\n\n[... {text.Length - MaxOutputCharacters} characters left out ...]\n\n" + text[^(MaxOutputCharacters * 2 / 3)..];
    }

    private static string Clip(string text, int length) => TextClip.Cut(text, length);
}
