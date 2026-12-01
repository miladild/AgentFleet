using System.Diagnostics;
using System.Text;

namespace AgentFleet;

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
        string filled = PlaceholderPattern().Replace(token, match =>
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

        if (workingDirectory is not null && !Directory.Exists(workingDirectory))
        {
            return new CustomToolResult(false, $"Error: the working folder does not exist: {workingDirectory}", stopwatch.ElapsedMilliseconds);
        }

        string? resolved = program.Contains('/') || program.Contains('\\') ? program : QuickProcess.FindOnPath(program);
        if (resolved is null || !File.Exists(resolved))
        {
            return new CustomToolResult(false, $"Error: {program} was not found on this computer (the backend's PATH).", stopwatch.ElapsedMilliseconds);
        }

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
            return new CustomToolResult(false, unsafeArgumentError, stopwatch.ElapsedMilliseconds);
        }

        using var process = new Process { StartInfo = startInfo };
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (stdout) stdout.AppendLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (stderr) stderr.AppendLine(e.Data); };
        try
        {
            process.Start();
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return new CustomToolResult(false, $"Error: could not start {program}: {exception.Message}", stopwatch.ElapsedMilliseconds);
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        TimeSpan timeout = TimeSpan.FromSeconds(tool.TimeoutSeconds ?? DefaultTimeoutSeconds);
        return await WaitForToolExitAsync(process, timeout, stdout, stderr, cancellationToken, stopwatch);
    }
}
