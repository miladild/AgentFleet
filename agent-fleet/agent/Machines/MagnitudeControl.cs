using System.Text.Json;

namespace AgentFleet;

/// <summary>
/// Stops Magnitude's model on this computer. Its inference API has no unload request and its control API answers on its own computer only,
/// so its command-line program is run as "magnitude models stop --json" (fixed arguments, the program found in its install folder or on
/// PATH by its exact name).
/// </summary>
internal static class MagnitudeControl
{
    private static readonly string[] StopArguments = ["models", "stop", "--json"];

    /// <summary>How long one run of the program may take in the running backend.</summary>
    public static readonly TimeSpan ProgramTimeout = TimeSpan.FromSeconds(20);

    /// <summary>Stops the model of the Magnitude installed on this computer, with its real program.</summary>
    /// <param name="cancellationToken">Cancels the run.</param>
    public static Task<EngineUnload> StopHereAsync(CancellationToken cancellationToken) =>
        StopAsync(FindProgram, (program, arguments, timeout, token) => QuickProcess.RunAsync(program, arguments, timeout, token), ProgramTimeout, cancellationToken);

    /// <summary>Runs the program and says what came of it.</summary>
    /// <param name="findProgram">The full path of the program, or null when it is not installed.</param>
    /// <param name="runProgram">Runs a program with fixed arguments and waits for it; null when it could not be started.</param>
    /// <param name="timeout">How long the run may take.</param>
    /// <param name="cancellationToken">Cancels the run.</param>
    public static async Task<EngineUnload> StopAsync(Func<string?> findProgram,
        Func<string, IReadOnlyList<string>, TimeSpan, CancellationToken, Task<QuickProcess.Result?>> runProgram, TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (findProgram() is not { } program)
        {
            return EngineUnload.Failed("its command-line program was not found. It gives its memory back by itself after it has been idle");
        }

        QuickProcess.Result? result = await runProgram(program, StopArguments, timeout, cancellationToken);
        return result switch
        {
            null => EngineUnload.Failed("its command-line program could not be started"),
            { TimedOut: true } => EngineUnload.Failed($"its command-line program did not finish within {timeout.TotalSeconds:0} seconds"),
            { ExitCode: 0 } => new EngineUnload(EngineUnloadOutcome.Unloaded),
            _ => ReadError(result)
        };
    }

    // Only the error's stable code is shown: its message is Magnitude's own text, which the fleet does not control.
    private static EngineUnload ReadError(QuickProcess.Result result)
    {
        string? code = ErrorCode(result.Error) ?? ErrorCode(result.Output);
        return code switch
        {
            null => EngineUnload.Failed($"its command-line program ended with exit code {result.ExitCode}") with { MayPass = true },
            _ when NothingLoaded(code) => new EngineUnload(EngineUnloadOutcome.NothingLoaded),
            _ => EngineUnload.Failed($"it answered {code}") with { MayPass = true }
        };
    }

    /// <summary>
    /// Magnitude's command-line program on this computer: in the folder its installer puts it in, else on PATH, matched by its exact
    /// file name only (magnitude.exe on Windows, magnitude elsewhere). Null when it is not found.
    /// </summary>
    public static string? FindProgram()
    {
        string name = OperatingSystem.IsWindows() ? "magnitude.exe" : "magnitude";
        IEnumerable<string> folders = OperatingSystem.IsWindows()
            ? [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Magnitude CLI")]
            : [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".magnitude", "bin")];
        folders = folders.Concat((Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(folder => folder.Trim('"')));
        foreach (string folder in folders)
        {
            try
            {
                string path = Path.Combine(folder, name);
                if (Path.IsPathFullyQualified(path) && File.Exists(path))
                {
                    return path;
                }
            }
            catch (ArgumentException)
            {
                // A malformed PATH entry.
            }
        }

        return null;
    }

    /// <summary>
    /// The code of the error Magnitude's program printed, or null. With --json an error is one document,
    /// {"error": {"message": "...", "code": "..."}}, whose code is a stable snake_case word; anything else gives null.
    /// </summary>
    internal static string? ErrorCode(string text)
    {
        int start = text.IndexOf('{', StringComparison.Ordinal);
        if (start < 0)
        {
            return null;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(text[start..]);
            return document.RootElement.ValueKind == JsonValueKind.Object &&
                   document.RootElement.TryGetProperty("error", out JsonElement error) && error.ValueKind == JsonValueKind.Object &&
                   error.TryGetProperty("code", out JsonElement code) && code.ValueKind == JsonValueKind.String &&
                   code.GetString() is { Length: > 0 and <= 64 } word && word.All(letter => letter is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_')
                ? word
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // The codes that mean there was no model to stop. Their exact spelling is Magnitude's; these are the plain readings of it.
    private static bool NothingLoaded(string code) =>
        code.Contains("no_active", StringComparison.Ordinal) || code.Contains("not_loaded", StringComparison.Ordinal) ||
        code.Contains("no_model", StringComparison.Ordinal) || code.Contains("not_running", StringComparison.Ordinal);
}
