using System.Diagnostics;
using System.Text;

namespace AgentFleet;

/// <summary>
/// Running a command tool: filling in its arguments from the model's values and starting its program with a time limit.
/// </summary>
internal static partial class CustomToolRunner
{
    /// <summary>The program and its arguments with the values filled in, or the reason it cannot run.</summary>
    public static (string Program, IReadOnlyList<string> Arguments, string? WorkingDirectory, string? Error) Prepare(
        FleetCustomToolConfig tool,
        IReadOnlyDictionary<string, string?> values)
    {
        foreach (FleetCustomToolParameter parameter in tool.Parameters ?? [])
        {
            values.TryGetValue(parameter.Name, out string? value);
            if (parameter.Required && string.IsNullOrWhiteSpace(value))
            {
                return (string.Empty, [], null, $"Error: {parameter.Name} is required ({parameter.Description ?? "no description"}).");
            }

            if (value is not null && (value.Length > MaxValueLength || value.Contains('\0')))
            {
                return (string.Empty, [], null, $"Error: the value for {parameter.Name} is too long or contains a NUL character.");
            }
        }

        IReadOnlyList<string> tokens = Tokenize(tool.Command);
        var arguments = new List<string>();
        foreach (string token in tokens.Skip(1))
        {
            string? filled = Fill(token, values);
            if (filled is not null)
            {
                arguments.Add(filled);
            }
        }

        string? workingDirectory = string.IsNullOrWhiteSpace(tool.WorkingDirectory) ? null : Fill(tool.WorkingDirectory.Trim(), values);
        return (tokens[0], arguments, workingDirectory, null);
    }

    // Fills a token's placeholders. A token whose placeholder has no value is left out altogether, so an optional
    // "--filter={filter}" disappears instead of becoming "--filter=".
    private static string? Fill(string token, IReadOnlyDictionary<string, string?> values)
    {
        bool dropped = false;
        string filled = CustomToolSpec.PlaceholderPattern().Replace(token, match =>
        {
            values.TryGetValue(match.Groups[1].Value, out string? value);
            if (string.IsNullOrEmpty(value))
            {
                dropped = true;
                return string.Empty;
            }

            return value;
        });
        return dropped ? null : filled;
    }

    /// <summary>
    /// Runs a command tool with the model's argument values and returns its outcome. An error result is returned, with nothing
    /// started, when an argument is wrong or the program or its working folder cannot be used.
    /// </summary>
    public static async Task<CustomToolResult> RunAsync(
        FleetCustomToolConfig tool,
        IReadOnlyDictionary<string, string?> values,
        CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        (string program, IReadOnlyList<string> arguments, string? workingDirectory, string? error) = Prepare(tool, values);
        if (error is not null)
        {
            return new CustomToolResult(false, error, stopwatch.ElapsedMilliseconds);
        }

        string? location = CheckLocation(program, workingDirectory, out string resolved);
        if (location is not null)
        {
            return new CustomToolResult(false, location, stopwatch.ElapsedMilliseconds);
        }

        TimeSpan timeout = TimeSpan.FromSeconds(tool.TimeoutSeconds ?? DefaultTimeoutSeconds);
        return await InOwnTempFolderAsync(stopwatch, async tempFolder =>
        {
            (ToolProcess? started, string? startError) = StartToolProcess(program, resolved, arguments, workingDirectory, tempFolder);
            return started is null
                ? new CustomToolResult(false, startError!, stopwatch.ElapsedMilliseconds)
                : await WaitForToolExitAsync(started, timeout, cancellationToken, stopwatch);
        });
    }

    // Runs the program with a temp folder of its own, like a plan's commands, so one that deletes its temp folder cannot delete the
    // machine's. Inside a plan run the folder sits under the run's temp root, otherwise under a root of its own; both go afterwards.
    // When the folder cannot be made the program does not run.
    private static async Task<CustomToolResult> InOwnTempFolderAsync(Stopwatch stopwatch, Func<string, Task<CustomToolResult>> run)
    {
        IDisposable? scope = null;
        string tempFolder;
        try
        {
            scope = CommandTempFolders.ForCommand();
            tempFolder = CommandTempFolders.CreateCommandFolder()!;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            scope?.Dispose();
            return new CustomToolResult(false, CommandTempFolders.FolderFailure(exception), stopwatch.ElapsedMilliseconds);
        }

        using (scope)
        {
            try
            {
                return await run(tempFolder);
            }
            finally
            {
                CommandTempFolders.Remove(tempFolder);
            }
        }
    }

    // The error to report when the program or its working folder cannot be used; null when both are there. resolved is the program's full path.
    private static string? CheckLocation(string program, string? workingDirectory, out string resolved)
    {
        resolved = string.Empty;
        if (workingDirectory is not null && !Directory.Exists(workingDirectory))
        {
            return $"Error: the working folder does not exist: {workingDirectory}";
        }

        string? found = program.Contains('/') || program.Contains('\\') ? program : QuickProcess.FindOnPath(program);
        if (found is null || !File.Exists(found))
        {
            return $"Error: {program} was not found on this computer (the backend's PATH).";
        }

        resolved = found;
        return null;
    }

    // A started tool process and the buffers its output is collected into. Output is only read once the process has started.
    private sealed record ToolProcess(Process Process, StringBuilder Stdout, StringBuilder Stderr);

    private static (ToolProcess? Started, string? Error) StartToolProcess(
        string program,
        string resolved,
        IReadOnlyList<string> arguments,
        string? workingDirectory,
        string tempFolder)
    {
        var startInfo = new ProcessStartInfo
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory ?? Environment.CurrentDirectory,
        };
        if (ConfigureStartInfo(startInfo, resolved, arguments) is { } unsafeArgumentError)
        {
            return (null, unsafeArgumentError);
        }

        CommandTempFolders.Apply(startInfo, tempFolder);
        NodeApi.RemoveKeys(startInfo.Environment);

        var process = new Process { StartInfo = startInfo };
        OutputBuffers output = OutputBuffers.Attach(process);
        try
        {
            process.Start();
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            process.Dispose();
            return (null, $"Error: could not start {program}: {exception.Message}");
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return (new ToolProcess(process, output.Stdout, output.Stderr), null);
    }
}
