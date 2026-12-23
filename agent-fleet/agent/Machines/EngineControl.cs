using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace AgentFleet;

/// <summary>What one engine turn-off did, in words for the owner. No key and no address of another computer is in it.</summary>
/// <param name="Engine">The engine's kind, a NodeApi value.</param>
/// <param name="Outcome">One of the outcome words below.</param>
/// <param name="Message">One sentence: what was done, or why nothing was.</param>
internal sealed record EngineTurnOffItem(string Engine, string Outcome, string Message)
{
    /// <summary>The engine gave its graphics memory back.</summary>
    public const string TurnedOff = "turnedOff";

    /// <summary>The engine had nothing loaded that it could give back.</summary>
    public const string Nothing = "nothing";

    /// <summary>The engine was left as it was on purpose: it is busy, or the fleet has no way to turn it off.</summary>
    public const string Skipped = "skipped";

    /// <summary>Turning it off was tried and did not work.</summary>
    public const string Failed = "failed";
}

/// <summary>What starting one engine did, in words for the owner. No key, program path or address is in it.</summary>
/// <param name="Outcome">One of the outcome words below.</param>
/// <param name="Message">One sentence: what was done, or why nothing was.</param>
internal sealed record EngineStartResult(string Outcome, string Message)
{
    /// <summary>The engine was started and answers.</summary>
    public const string Started = "started";

    /// <summary>Nothing was run: the fleet may not start this engine now, or there was nothing to start.</summary>
    public const string Refused = "refused";

    /// <summary>Starting it was tried and did not work.</summary>
    public const string Failed = "failed";
}

/// <summary>Whether the fleet can start a machine's engine, read from files only.</summary>
/// <param name="CanStart">True when the fleet is able to start it: it is Junie Local at an address on this computer, at the port its own settings name, and its program is installed.</param>
/// <param name="Version">The installed version a start would run, such as 0.4.6; null when CanStart is false. Never a path.</param>
internal sealed record EngineStartInfo(bool CanStart, string? Version)
{
    /// <summary>The answer for an engine the fleet cannot start.</summary>
    public static EngineStartInfo None { get; } = new(false, null);
}

/// <summary>What the engine control reaches the engines through, faked in tests.</summary>
/// <param name="Client">Makes the HTTP client the engines' APIs are called with: one that never follows a redirect.</param>
/// <param name="RunProgram">Runs a program with fixed arguments (no shell) and waits for it; null when it could not be started.</param>
/// <param name="FindMagnitude">The full path of Magnitude's command-line program on this computer, or null when it is not installed.</param>
/// <param name="CallTimeout">How long one API call may take.</param>
/// <param name="ProgramTimeout">How long one run of an engine's own program may take before it is stopped.</param>
/// <param name="StartProgram">Runs an engine's start program with fixed arguments in a folder (no shell, no window, no output kept)
/// and waits for it up to the given time; null when it could not be started. Not set: no program can be started.</param>
/// <param name="Pause">Waits between two questions to an engine that was just started. Not set: a real wait.</param>
/// <param name="Time">The clock the five minutes between two starts are counted on. Not set: the system clock.</param>
/// <param name="CardGuard">Clears the Ollama models off the graphics card before an engine is started. Not set: nothing is cleared.</param>
internal sealed record EngineControlSeams(
    Func<HttpClient> Client,
    Func<string, IReadOnlyList<string>, TimeSpan, CancellationToken, Task<QuickProcess.Result?>> RunProgram,
    Func<string?> FindMagnitude,
    TimeSpan CallTimeout,
    TimeSpan ProgramTimeout,
    Func<string, IReadOnlyList<string>, string, TimeSpan, CancellationToken, Task<QuickProcess.Result?>>? StartProgram = null,
    Func<TimeSpan, CancellationToken, Task>? Pause = null,
    TimeProvider? Time = null,
    GraphicsCardGuard? CardGuard = null)
{
    /// <summary>The seams the backend uses: real HTTP through the given client, real programs, ten and twenty seconds.</summary>
    public static EngineControlSeams Real(Func<HttpClient> client) =>
        new(client, (program, arguments, timeout, cancellationToken) => QuickProcess.RunAsync(program, arguments, timeout, cancellationToken),
            EngineControl.FindMagnitudeProgram, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(20),
            JunieLauncher.RunProgramAsync, (delay, cancellationToken) => Task.Delay(delay, cancellationToken), TimeProvider.System,
            GraphicsCardGuard.Shared);
}

/// <summary>
/// Turns one engine off through the engine's own controls, never by ending its process, so the engine keeps running and loads a
/// model again on its next request; nothing needs starting again by hand.
/// <list type="bullet">
/// <item>Ollama: the models listed in its loaded-model list (api/ps) that the switch left unused are each unloaded by asking for
/// them with keep_alive 0. A model that is not loaded is not asked for, since that would load it. The server itself is never
/// stopped: the routing model and downloads run on it.</item>
/// <item>Junie Local: its gateway's own unload request (POST /v1/unload, with its key). The gateway refuses it while a request is
/// running, which is reported as busy.</item>
/// <item>Magnitude: its inference API has no unload request, and its control API answers on its own computer only, so on this
/// computer its command-line program is run as "magnitude models stop --json" (fixed arguments, the program found in its install
/// folder or on PATH by its exact name). On another computer it is left as it is.</item>
/// <item>Strata: its own unload request (POST /v1/unload, with its key when there is one), on this computer or another. It refuses while
/// a request is running, which is reported as busy.</item>
/// <item>Any other OpenAI-compatible server is left as it is: there is no common way to turn one off.</item>
/// </list>
/// It also starts the one engine that stops when nothing listens: Junie Local's gateway, on this computer only and only when the
/// owner asks (see JunieLauncher). The fleet never starts an engine by itself.
/// </summary>
internal sealed class EngineControl(EngineControlSeams seams)
{
    private static readonly string[] MagnitudeStop = ["models", "stop", "--json"];

    private readonly JunieLauncher _junie = new(seams);

    /// <summary>Turns the engine off and says what happened. Never throws for an engine that fails; only cancellation ends it early.</summary>
    public Task<EngineTurnOffItem> TurnOffAsync(EngineTarget target, CancellationToken cancellationToken) => target.Api switch
    {
        NodeApi.Ollama => UnloadOllamaAsync(target, cancellationToken),
        NodeApi.Junie => UnloadJunieAsync(target, cancellationToken),
        NodeApi.Magnitude => StopMagnitudeAsync(target, cancellationToken),
        NodeApi.Strata => UnloadStrataAsync(target, cancellationToken),
        _ => Task.FromResult(new EngineTurnOffItem(target.Api, EngineTurnOffItem.Skipped,
            $"Did not turn off the OpenAI-compatible server {target.Where}: the fleet has no way to turn it off."))
    };

    /// <summary>
    /// Starts the machine's engine when the fleet can (only Junie Local, see JunieLauncher) and says what happened. Never throws for
    /// an engine that fails to start; only cancellation ends it early. Nothing in the request chooses what runs.
    /// </summary>
    /// <param name="node">The machine, as configured.</param>
    /// <param name="cancellationToken">Cancels the start.</param>
    public Task<EngineStartResult> StartAsync(FleetNodeDefinition node, CancellationToken cancellationToken) =>
        node.IsJunie
            ? _junie.StartAsync(node, cancellationToken)
            : Task.FromResult(new EngineStartResult(EngineStartResult.Refused,
                $"Did not start {LabelOf(node.Api)} for machine \"{node.Name}\": the fleet has no way to start it."));

    /// <summary>Whether the fleet can start the machine's engine, read from files only: nothing is run and the engine is not asked.</summary>
    /// <param name="node">The machine, as configured.</param>
    public EngineStartInfo Describe(FleetNodeDefinition node) => node.IsJunie ? _junie.Describe(node) : EngineStartInfo.None;

    /// <summary>True when the machine's engine answers at its address now, so there is nothing to start. Only Junie Local is asked.</summary>
    /// <param name="node">The machine, as configured.</param>
    /// <param name="cancellationToken">Cancels the question.</param>
    public Task<bool> AnswersAsync(FleetNodeDefinition node, CancellationToken cancellationToken) =>
        node.IsJunie ? _junie.AnswersAsync(node, cancellationToken) : Task.FromResult(false);

    /// <summary>The engine's name as it is written in a message.</summary>
    public static string LabelOf(string? api) => api == NodeApi.OpenAi ? "the OpenAI-compatible server" : NodeApi.LabelOf(api);

    /// <summary>
    /// Magnitude's command-line program on this computer: in the folder its installer puts it in, else on PATH, matched by its exact
    /// file name only (magnitude.exe on Windows, magnitude elsewhere). Null when it is not found.
    /// </summary>
    public static string? FindMagnitudeProgram()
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

    private async Task<EngineTurnOffItem> UnloadOllamaAsync(EngineTarget target, CancellationToken cancellationToken)
    {
        string where = target.Where;
        IReadOnlyList<string> loaded;
        try
        {
            loaded = await LoadedOllamaModelsAsync(target.Root, cancellationToken);
        }
        catch (EngineCallException exception)
        {
            return new(NodeApi.Ollama, EngineTurnOffItem.Failed, $"Could not turn off Ollama {where}: {exception.Message}");
        }

        string[] unused = [.. loaded.Where(name => target.Models.Any(model => EngineSwitch.SameModel(model, name)))];
        if (unused.Length == 0)
        {
            return new(NodeApi.Ollama, EngineTurnOffItem.Nothing, $"Ollama {where} had none of the models it no longer serves loaded.");
        }

        var unloaded = new List<string>();
        var problems = new List<string>();
        foreach (string model in unused)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(target.Root, "api/generate"))
                {
                    Content = JsonContent.Create(new Dictionary<string, object> { ["model"] = model, ["keep_alive"] = 0 })
                };
                (HttpStatusCode status, _) = await SendAsync(request, cancellationToken);
                if ((int)status is >= 200 and < 300)
                {
                    unloaded.Add(model);
                }
                else
                {
                    problems.Add($"{model} (it answered with HTTP {(int)status})");
                }
            }
            catch (EngineCallException exception)
            {
                problems.Add($"{model} ({exception.Message})");
            }
        }

        string done = unloaded.Count == 0
            ? string.Empty
            : $"Unloaded {Count(unloaded.Count)} from Ollama {where}: {string.Join(", ", unloaded)}.";
        string failed = problems.Count == 0 ? string.Empty : $"Could not unload from Ollama {where}: {string.Join("; ", problems)}.";
        return new(NodeApi.Ollama, problems.Count == 0 ? EngineTurnOffItem.TurnedOff : EngineTurnOffItem.Failed,
            string.Join(" ", new[] { done, failed }.Where(part => part.Length > 0)));
    }

    private async Task<IReadOnlyList<string>> LoadedOllamaModelsAsync(Uri root, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(root, "api/ps"));
        (HttpStatusCode status, string body) = await SendAsync(request, cancellationToken);
        if (!IsSuccess(status))
        {
            throw new EngineCallException($"it answered with HTTP {(int)status} when asked for its loaded models.");
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            if (!document.RootElement.TryGetProperty("models", out JsonElement models) || models.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            return [.. models.EnumerateArray()
                .Select(model => model.ValueKind == JsonValueKind.Object && model.TryGetProperty("name", out JsonElement name) && name.ValueKind == JsonValueKind.String
                    ? name.GetString()
                    : null)
                .OfType<string>()];
        }
        catch (JsonException)
        {
            throw new EngineCallException("its list of loaded models could not be read.");
        }
    }

    private async Task<EngineTurnOffItem> UnloadJunieAsync(EngineTarget target, CancellationToken cancellationToken)
    {
        string where = target.Where;
        try
        {
            using HttpRequestMessage request = NodeApi.WithKey(new HttpRequestMessage(HttpMethod.Post, new Uri(target.Root, "v1/unload")), NodeApi.Junie);
            (HttpStatusCode status, string body) = await SendAsync(request, cancellationToken);
            return status switch
            {
                _ when IsSuccess(status) && StatusWord(body) == "no_model_loaded" =>
                    new(NodeApi.Junie, EngineTurnOffItem.Nothing, $"Junie Local {where} had no model loaded."),
                _ when IsSuccess(status) =>
                    new(NodeApi.Junie, EngineTurnOffItem.TurnedOff, $"Turned off Junie Local {where}: its model is unloaded, and it loads it again on its next request."),
                HttpStatusCode.Conflict =>
                    new(NodeApi.Junie, EngineTurnOffItem.Skipped, $"Did not turn off Junie Local {where}: it is answering a request right now."),
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
                    new(NodeApi.Junie, EngineTurnOffItem.Failed, $"Could not turn off Junie Local {where}: it refused the key (HTTP {(int)status}). {NodeApi.KeyAdvice(NodeApi.Junie)}"),
                _ => new(NodeApi.Junie, EngineTurnOffItem.Failed, $"Could not turn off Junie Local {where}: it answered with HTTP {(int)status}.")
            };
        }
        catch (EngineCallException exception)
        {
            return new(NodeApi.Junie, EngineTurnOffItem.Failed, $"Could not turn off Junie Local {where}: {exception.Message}");
        }
    }

    private async Task<EngineTurnOffItem> UnloadStrataAsync(EngineTarget target, CancellationToken cancellationToken)
    {
        string where = target.Where;
        StrataUnload answer = await StrataControl.UnloadAsync(seams.Client(), target.Root, seams.CallTimeout, cancellationToken);
        return answer.Outcome switch
        {
            StrataUnloadOutcome.Unloaded =>
                new(NodeApi.Strata, EngineTurnOffItem.TurnedOff, $"Turned off Strata {where}: its model is unloaded, and it loads it again on its next request."),
            StrataUnloadOutcome.NothingLoaded => new(NodeApi.Strata, EngineTurnOffItem.Nothing, $"Strata {where} had no model loaded."),
            StrataUnloadOutcome.NotRunning => new(NodeApi.Strata, EngineTurnOffItem.Nothing, $"Strata {where} is not running."),
            StrataUnloadOutcome.Busy => new(NodeApi.Strata, EngineTurnOffItem.Skipped, $"Did not turn off Strata {where}: it is answering a request right now."),
            StrataUnloadOutcome.RefusedKey => Failed($"it refused the key (HTTP {answer.Status}). {NodeApi.KeyAdvice(NodeApi.Strata)}"),
            StrataUnloadOutcome.NoAnswer => Failed($"it could not be reached, or did not answer within {seams.CallTimeout.TotalSeconds:0.#} seconds."),
            StrataUnloadOutcome.Error => Failed($"it answered with HTTP {answer.Status}."),
            _ => Failed("it did not confirm that its model is unloaded.")
        };

        EngineTurnOffItem Failed(string why) => new(NodeApi.Strata, EngineTurnOffItem.Failed, $"Could not turn off Strata {where}: {why}");
    }

    private async Task<EngineTurnOffItem> StopMagnitudeAsync(EngineTarget target, CancellationToken cancellationToken)
    {
        string where = target.Where;
        if (!target.ThisComputer)
        {
            return new(NodeApi.Magnitude, EngineTurnOffItem.Skipped,
                $"Did not turn off Magnitude {where}: the fleet can stop its model only on this computer. It gives its memory back by itself after it has been idle.");
        }

        if (seams.FindMagnitude() is not { } program)
        {
            return new(NodeApi.Magnitude, EngineTurnOffItem.Failed,
                $"Could not turn off Magnitude {where}: its command-line program was not found. It gives its memory back by itself after it has been idle.");
        }

        QuickProcess.Result? result = await seams.RunProgram(program, MagnitudeStop, seams.ProgramTimeout, cancellationToken);
        if (result is null)
        {
            return new(NodeApi.Magnitude, EngineTurnOffItem.Failed, $"Could not turn off Magnitude {where}: its command-line program could not be started.");
        }

        if (result.TimedOut)
        {
            return new(NodeApi.Magnitude, EngineTurnOffItem.Failed,
                $"Could not turn off Magnitude {where}: its command-line program did not finish within {seams.ProgramTimeout.TotalSeconds:0} seconds.");
        }

        if (result.ExitCode == 0)
        {
            return new(NodeApi.Magnitude, EngineTurnOffItem.TurnedOff, $"Turned off Magnitude {where}: its model is stopped, and it loads it again on its next request.");
        }

        // Only the error's stable code is shown: its message is Magnitude's own text, which the fleet does not control.
        string? code = MagnitudeErrorCode(result.Error) ?? MagnitudeErrorCode(result.Output);
        return code is not null && NothingLoaded(code)
            ? new(NodeApi.Magnitude, EngineTurnOffItem.Nothing, $"Magnitude {where} had no model loaded.")
            : new(NodeApi.Magnitude, EngineTurnOffItem.Failed, code is null
                ? $"Could not turn off Magnitude {where}: its command-line program ended with exit code {result.ExitCode}."
                : $"Could not turn off Magnitude {where}: it answered {code}.");
    }

    /// <summary>
    /// The code of the error Magnitude's program printed, or null. With --json an error is one document,
    /// {"error": {"message": "...", "code": "..."}}, whose code is a stable snake_case word; anything else gives null.
    /// </summary>
    internal static string? MagnitudeErrorCode(string text)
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

    private static string? StatusWord(string body)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            return document.RootElement.ValueKind == JsonValueKind.Object &&
                   document.RootElement.TryGetProperty("status", out JsonElement status) && status.ValueKind == JsonValueKind.String
                ? status.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // One call with the time limit. Its failure is told in words with no address in them.
    private async Task<(HttpStatusCode Status, string Body)> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(seams.CallTimeout);
        try
        {
            using HttpResponseMessage response = await seams.Client().SendAsync(request, limit.Token);
            return (response.StatusCode, await response.Content.ReadAsStringAsync(limit.Token));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new EngineCallException($"it did not answer within {seams.CallTimeout.TotalSeconds:0.#} seconds.");
        }
        catch (HttpRequestException)
        {
            throw new EngineCallException("it could not be reached.");
        }
    }

    private static bool IsSuccess(HttpStatusCode status) => (int)status is >= 200 and < 300;

    private static string Count(int models) => models == 1 ? "1 model" : $"{models} models";

    private sealed class EngineCallException(string message) : Exception(message);
}
