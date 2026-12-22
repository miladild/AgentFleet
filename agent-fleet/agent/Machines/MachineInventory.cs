using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AgentFleet;

/// <summary>What the machines view reads from, faked in tests.</summary>
/// <param name="Nodes">The configured machines, read fresh on every call so a saved config is picked up.</param>
/// <param name="Clients">HTTP clients for the Ollama model lists.</param>
/// <param name="ClientName">The named client to use: one that never follows a redirect, so a request cannot move to another host.</param>
/// <param name="Shells">Opens SSH workspace shells for the hardware commands.</param>
/// <param name="ReadThisComputer">Reads the graphics cards and memory of the computer the backend runs on.</param>
/// <param name="IsThisMachine">True for an Ollama root on the computer the backend runs on.</param>
/// <param name="Time">The clock the hardware cache ages by.</param>
internal sealed record MachineInventorySeams(
    Func<IReadOnlyList<FleetNodeDefinition>> Nodes,
    IHttpClientFactory Clients,
    string ClientName,
    IWorkspaceShellFactory Shells,
    Func<CancellationToken, Task<MachineHardware>> ReadThisComputer,
    Func<Uri, bool> IsThisMachine,
    TimeProvider Time);

/// <summary>The time limits of the machines view.</summary>
/// <param name="TagsTimeout">How long one machine's model list may take.</param>
/// <param name="HardwareWait">How long an answer waits for a hardware reading that is still running; after that it says "checking".</param>
/// <param name="HardwareLimit">The longest one hardware reading may take in all (sign-in and commands).</param>
/// <param name="KnownFor">How long a hardware reading is reused.</param>
/// <param name="FailedFor">How long a failed reading is reused before it is tried again.</param>
/// <param name="RefreshAfter">How old a reading must be before a refresh reads again, so repeated clicks do not sign in again and again.</param>
internal sealed record MachineInventoryLimits(
    TimeSpan TagsTimeout, TimeSpan HardwareWait, TimeSpan HardwareLimit, TimeSpan KnownFor, TimeSpan FailedFor, TimeSpan RefreshAfter = default)
{
    /// <summary>The limits the backend uses.</summary>
    public static MachineInventoryLimits Default { get; } = new(
        TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(6), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(2), TimeSpan.FromSeconds(10));
}

/// <summary>Every machine of the fleet, read now.</summary>
internal sealed record MachineInventoryView(DateTimeOffset CheckedAtUtc, IReadOnlyList<MachineView> Machines);

/// <summary>
/// One machine: one Ollama server, with every config entry that uses it. Nothing in it names the machine's address, the SSH
/// account, its key or its host key.
/// </summary>
/// <param name="Id">The name of its first config entry, used to find it.</param>
/// <param name="Nodes">The config entries that use this server, in config order.</param>
/// <param name="ThisComputer">The server runs on the computer the backend runs on.</param>
/// <param name="Api">"ollama"; "openai" for an OpenAI-compatible server that lists no Ollama models; "magnitude" for a Magnitude server and "junie" for a Junie Local server, whose lists have names but no sizes.</param>
/// <param name="TurnedOff">Every entry that uses it is turned off by its setting, so it was not contacted.</param>
/// <param name="Reachable">The model list was read; false when the server did not answer; null when it was not asked.</param>
/// <param name="ModelsProblem">Why there is no model list, in words.</param>
/// <param name="Models">The installed models, largest first; null when they could not be read.</param>
/// <param name="Missing">Config entries whose model this server does not have.</param>
/// <param name="Hardware">Its graphics cards and memory.</param>
internal sealed record MachineView(
    string Id,
    IReadOnlyList<MachineNodeView> Nodes,
    bool ThisComputer,
    string Api,
    bool TurnedOff,
    bool? Reachable,
    string? ModelsProblem,
    IReadOnlyList<InstalledModelView>? Models,
    IReadOnlyList<MissingModelView> Missing,
    HardwareView Hardware);

/// <summary>One config entry on a machine: its name, the model it is set to use and its role.</summary>
internal sealed record MachineNodeView(string Name, string Model, string? Tier, bool Vision, bool Fallback, bool TurnedOff);

/// <summary>One installed model, with the config entries that use it.</summary>
internal sealed record InstalledModelView(string Name, long SizeBytes, string? ParameterSize, string? Quantization, string? Family, IReadOnlyList<string> UsedBy);

/// <summary>A config entry whose model the machine does not have.</summary>
internal sealed record MissingModelView(string Node, string Model);

/// <summary>A machine's hardware as the view shows it: a reading, or "checking" while one is still running.</summary>
internal sealed record HardwareView(
    string State,
    string? Source,
    string? Os,
    IReadOnlyList<GpuCard> Gpus,
    double? VramGb,
    double? RamGb,
    string? Reason,
    DateTimeOffset? CheckedAtUtc)
{
    /// <summary>A reading is still running.</summary>
    public const string CheckingState = "checking";

    /// <summary>The view of a finished reading.</summary>
    public static HardwareView Of(MachineHardware hardware) =>
        new(hardware.State, hardware.Source, hardware.Os, hardware.Gpus, hardware.VramGb, hardware.RamGb, hardware.Reason, hardware.CheckedAtUtc);
}

/// <summary>
/// Lists every machine of the fleet with its installed models, the models the fleet uses on it, and its graphics cards and
/// memory. Config entries that share one Ollama server (a vision entry beside a text one, say) are one machine. Each server's
/// model list is read with a short time limit and all in parallel, so one machine that does not answer never holds up the rest.
/// Hardware is read on this computer for the backend's own server, over the SSH workspace for the others, and not at all for a
/// machine with neither: then it is shown as unknown, never guessed. Readings are cached, and an answer never waits long for one.
/// </summary>
internal sealed class MachineInventory(MachineInventorySeams seams, MachineInventoryLimits? limits = null)
{
    private const string OpenAiApi = "openai";

    private readonly MachineInventoryLimits _limits = limits ?? MachineInventoryLimits.Default;
    private readonly ConcurrentDictionary<string, HardwareEntry> _hardware = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    /// <summary>True when the workspace pins a SHA256 host key; a workspace without one is never contacted.</summary>
    public static bool HasPinnedHostKey(FleetWorkerWorkspaceConfig workspace) =>
        !string.IsNullOrWhiteSpace(workspace.HostKey) && workspace.HostKey.Trim().StartsWith("SHA256:", StringComparison.Ordinal);

    /// <summary>Reads every machine now. With <paramref name="refresh"/> the hardware is read again unless a reading is already running.</summary>
    public async Task<MachineInventoryView> ReadAsync(bool refresh, CancellationToken cancellationToken)
    {
        DateTimeOffset now = seams.Time.GetUtcNow();
        List<IGrouping<string, FleetNodeDefinition>> servers = [.. seams.Nodes().GroupBy(node => ServerKey(node.OllamaRoot), StringComparer.Ordinal)];
        MachineView[] machines = await Task.WhenAll(servers.Select(server => ReadMachineAsync([.. server], refresh, cancellationToken)));
        return new MachineInventoryView(now, machines);
    }

    private async Task<MachineView> ReadMachineAsync(IReadOnlyList<FleetNodeDefinition> nodes, bool refresh, CancellationToken cancellationToken)
    {
        FleetNodeDefinition first = nodes[0];
        Uri root = first.OllamaRoot;
        bool turnedOff = nodes.All(node => node.IsTurnedOff);
        bool thisComputer = seams.IsThisMachine(root);
        string api = nodes.Any(node => node.IsMagnitude) ? NodeApi.Magnitude
            : nodes.Any(node => node.IsJunie) ? NodeApi.Junie
            : nodes.Any(node => string.Equals(node.Api, OpenAiApi, StringComparison.OrdinalIgnoreCase)) ? OpenAiApi : NodeApi.Ollama;

        Task<HardwareView> hardware = turnedOff
            ? Task.FromResult(HardwareView.Of(MachineHardware.Unknown("Turned off by its setting, so it is not contacted.")))
            : HardwareAsync(nodes, thisComputer, refresh, cancellationToken);

        (bool? reachable, string? problem, IReadOnlyList<TagsModel>? listed) = turnedOff
            ? (null, "Turned off by its setting, so it is not contacted.", null)
            : api switch
            {
                OpenAiApi => (null, "This server is reached through the OpenAI-compatible API, which does not list installed models with their sizes.", null),
                NodeApi.Magnitude or NodeApi.Junie => await EngineListAsync(nodes.First(node => node.HoldsOneModel), cancellationToken),
                _ => await TagsAsync(root, cancellationToken)
            };

        IReadOnlyList<InstalledModelView>? models = listed?
            .Where(model => !string.IsNullOrWhiteSpace(model.Name))
            .Select(model => new InstalledModelView(
                model.Name!,
                model.Size,
                Blank(model.Details?.ParameterSize),
                Blank(model.Details?.QuantizationLevel),
                Blank(model.Details?.Family),
                [.. nodes.Where(node => Uses(node, model)).Select(node => node.Name)]))
            .OrderByDescending(model => model.SizeBytes)
            .ThenBy(model => model.Name, StringComparer.Ordinal)
            .ToList();

        IReadOnlyList<MissingModelView> missing = listed is null
            ? []
            : [.. nodes.Where(node => !listed.Any(model => !string.IsNullOrWhiteSpace(model.Name) && Uses(node, model)))
                .Select(node => new MissingModelView(node.Name, node.Model))];

        return new MachineView(
            first.Name,
            [.. nodes.Select(node => new MachineNodeView(node.Name, node.Model, node.Vision ? null : node.Tier ?? FleetTiers.Standard, node.Vision, node.Fallback, node.IsTurnedOff))],
            thisComputer,
            api,
            turnedOff,
            reachable,
            problem,
            models,
            missing,
            await hardware);
    }

    // A Magnitude or Junie Local server's model list, in the shape of Ollama's: its names (the Ollama name when the model came from
    // Ollama), with no sizes, since neither gives them. The address and the key are never put in the reason.
    private async Task<(bool? Reachable, string? Problem, IReadOnlyList<TagsModel>? Models)> EngineListAsync(
        FleetNodeDefinition node, CancellationToken cancellationToken)
    {
        string engine = NodeApi.LabelOf(node.Api);
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(_limits.TagsTimeout);
        try
        {
            HttpClient client = seams.Clients.CreateClient(seams.ClientName);
            using HttpRequestMessage request = NodeApi.WithKey(new HttpRequestMessage(HttpMethod.Get, node.ModelsEndpoint), node.Api);
            using HttpResponseMessage response = await client.SendAsync(request, limit.Token);
            if (!response.IsSuccessStatusCode)
            {
                return (false, RefusalOf(node, engine, response.StatusCode), null);
            }

            IReadOnlyList<EngineModels.Entry> entries = EngineModels.Parse(await response.Content.ReadFromJsonAsync<EngineModels.ModelsReply>(limit.Token));
            return (true, null, [.. entries.Select(entry => new TagsModel(entry.Name, 0, null, entry.Id))]);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return (false, $"{engine} did not answer within {_limits.TagsTimeout.TotalSeconds:0.#} seconds.", null);
        }
        catch (Exception exception) when (EngineModels.IsReadFailure(exception))
        {
            return (false, exception is HttpRequestException ? $"{engine} could not be reached." : $"{engine}'s model list could not be read.", null);
        }
    }

    // Why the list was refused: a missing or wrong key is told apart from the 404 Magnitude answers with while it starts.
    private static string RefusalOf(FleetNodeDefinition node, string engine, HttpStatusCode status) =>
        status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
            ? $"{engine} refused the request (HTTP {(int)status}): it asks for a key. {NodeApi.KeyAdvice(node.Api)}"
            : node.IsMagnitude
                ? $"{engine} answered with HTTP {(int)status} when asked for its models (it answers 404 while it starts)."
                : $"{engine} answered with HTTP {(int)status} when asked for its models.";

    // One machine's model list. The address is never put in the reason, so the answer names no host.
    private async Task<(bool? Reachable, string? Problem, IReadOnlyList<TagsModel>? Models)> TagsAsync(Uri root, CancellationToken cancellationToken)
    {
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(_limits.TagsTimeout);
        try
        {
            HttpClient client = seams.Clients.CreateClient(seams.ClientName);
            using HttpResponseMessage response = await client.GetAsync(OllamaAddress.Endpoint(root, OllamaAddress.TagsPath), limit.Token);
            if (!response.IsSuccessStatusCode)
            {
                return (false, $"Ollama answered with HTTP {(int)response.StatusCode} when asked for its models.", null);
            }

            TagsAnswer? answer = await response.Content.ReadFromJsonAsync<TagsAnswer>(limit.Token);
            return (true, null, answer?.Models ?? []);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return (false, $"Ollama did not answer within {_limits.TagsTimeout.TotalSeconds:0.#} seconds.", null);
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or NotSupportedException)
        {
            return (false, exception is HttpRequestException ? "Ollama could not be reached." : "Ollama's model list could not be read.", null);
        }
    }

    // The machine's hardware: a cached reading, or a new one started now. The answer waits a short while for a running reading
    // and says "checking" after that; the reading goes on and the next call picks it up.
    private async Task<HardwareView> HardwareAsync(IReadOnlyList<FleetNodeDefinition> nodes, bool thisComputer, bool refresh, CancellationToken cancellationToken)
    {
        FleetWorkerWorkspaceConfig? workspace = nodes.Where(node => !node.IsTurnedOff).Select(node => node.Workspace).FirstOrDefault(found => found is not null)
            ?? nodes.Select(node => node.Workspace).FirstOrDefault(found => found is not null);
        if (!thisComputer && workspace is null)
        {
            return HardwareView.Of(MachineHardware.Unknown("No SSH workspace is set for this machine, so its graphics card and memory are not read."));
        }

        if (!thisComputer && !HasPinnedHostKey(workspace!))
        {
            return HardwareView.Of(MachineHardware.Unknown("Its SSH workspace has no pinned host key, so it is not contacted."));
        }

        string key = thisComputer ? "this-computer" : $"ssh|{workspace!.Host.Trim().ToLowerInvariant()}|{workspace.Port}|{workspace.User}|{workspace.Platform}";
        Task<MachineHardware> reading = Current(key, () => thisComputer ? ReadThisComputerAsync() : ReadOverSshAsync(workspace!), refresh);

        Task finished = await Task.WhenAny(reading, Task.Delay(_limits.HardwareWait, cancellationToken));
        cancellationToken.ThrowIfCancellationRequested();
        return finished == reading
            ? HardwareView.Of(await reading)
            : new HardwareView(HardwareView.CheckingState, thisComputer ? "this-computer" : "ssh", null, [], null, null, "Reading the graphics card and memory.", null);
    }

    private Task<MachineHardware> Current(string key, Func<Task<MachineHardware>> start, bool refresh)
    {
        lock (_gate)
        {
            DateTimeOffset now = seams.Time.GetUtcNow();
            if (_hardware.TryGetValue(key, out HardwareEntry? entry))
            {
                // Result is only read once the reading has finished: reading it earlier would wait for it here.
                if (!entry.Reading.IsCompleted)
                {
                    return entry.Reading;
                }

                if (entry.Reading.IsCompletedSuccessfully)
                {
                    MachineHardware done = entry.Reading.Result;
                    TimeSpan age = now - done.CheckedAtUtc.GetValueOrDefault(now);
                    bool fresh = age < (done.State == MachineHardware.KnownState ? _limits.KnownFor : _limits.FailedFor);
                    if (fresh && (!refresh || age < _limits.RefreshAfter))
                    {
                        return entry.Reading;
                    }
                }
            }

            Task<MachineHardware> reading = start();
            _hardware[key] = new HardwareEntry(reading);
            return reading;
        }
    }

    // Neither reading is tied to the request that started it: a reading that outlives its first answer is kept for the next one.
    private async Task<MachineHardware> ReadThisComputerAsync()
    {
        await Task.Yield();
        using var limit = new CancellationTokenSource(_limits.HardwareLimit);
        try
        {
            // Stamped by the inventory's clock, which the cache ages by.
            MachineHardware read = await seams.ReadThisComputer(limit.Token);
            return read with { CheckedAtUtc = seams.Time.GetUtcNow() };
        }
        catch (Exception exception) when (exception is OperationCanceledException or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            return MachineHardware.Failed("this-computer", "This computer's graphics card and memory could not be read.", seams.Time.GetUtcNow());
        }
    }

    private async Task<MachineHardware> ReadOverSshAsync(FleetWorkerWorkspaceConfig workspace)
    {
        await Task.Yield();
        using var limit = new CancellationTokenSource(_limits.HardwareLimit);
        try
        {
            using IRemoteShell shell = await seams.Shells.OpenAsync(workspace, limit.Token);
            MachineHardware read = await RemoteHardware.ReadAsync(shell, workspace.Platform, seams.Time.GetUtcNow(), limit.Token);
            return read with { CheckedAtUtc = seams.Time.GetUtcNow() };
        }
        catch (WorkspaceShellException exception)
        {
            return MachineHardware.Failed("ssh", exception.Message, seams.Time.GetUtcNow());
        }
        catch (OperationCanceledException)
        {
            return MachineHardware.Failed("ssh", $"The SSH reading did not finish within {_limits.HardwareLimit.TotalSeconds:0} seconds.", seams.Time.GetUtcNow());
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or Renci.SshNet.Common.SshException or System.Net.Sockets.SocketException)
        {
            return MachineHardware.Failed("ssh", "The SSH reading stopped part way.", seams.Time.GetUtcNow());
        }
    }

    /// <summary>Reads the computer the backend runs on: every NVIDIA card (or the biggest other adapter) and the memory.</summary>
    public static async Task<MachineHardware> ReadThisComputerWithProbeAsync(CancellationToken cancellationToken)
    {
        HardwareInfo info = await HardwareProbe.ReadAsync(cancellationToken);
        IReadOnlyList<GpuCard> cards = await HardwareProbe.CardsAsync(cancellationToken);
        if (cards.Count == 0 && info.Gpu is not null && info.ModelMemoryGb > 0)
        {
            cards = [new GpuCard(info.Gpu, info.ModelMemoryGb)];
        }

        return MachineHardware.Known(
            "this-computer",
            info.OsFamily,
            cards,
            info.RamGb > 0 ? info.RamGb : null,
            DateTimeOffset.UtcNow, // the inventory stamps its own clock over this
            cards.Count == 0 ? "No graphics card with its own memory was found." : null);
    }

    // One server per scheme, host and port, compared without case.
    private static string ServerKey(Uri root) => $"{root.Scheme}://{root.Host.ToLowerInvariant()}:{root.Port}";

    // Ollama lists "name:tag" even for a model named without a tag; a missing tag means "latest" (as in FleetHealthMonitor).
    private static bool Uses(FleetNodeDefinition node, TagsModel model) =>
        SameModel(node.Model, model.Name!) || model.Alias is not null && SameModel(node.Model, model.Alias);

    private static bool SameModel(string configured, string installed) =>
        string.Equals(WithTag(configured.Trim()), WithTag(installed.Trim()), StringComparison.OrdinalIgnoreCase);

    private static string WithTag(string name) => name.Contains(':') ? name : $"{name}:latest";

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private sealed record HardwareEntry(Task<MachineHardware> Reading);

    private sealed record TagsAnswer([property: JsonPropertyName("models")] IReadOnlyList<TagsModel>? Models);

    // Alias: a second name a config entry may use for the model (Magnitude's own id beside the Ollama name). Never read from JSON.
    private sealed record TagsModel(
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("size")] long Size,
        [property: JsonPropertyName("details")] TagsDetails? Details,
        [property: JsonIgnore] string? Alias = null);

    private sealed record TagsDetails(
        [property: JsonPropertyName("family")] string? Family,
        [property: JsonPropertyName("parameter_size")] string? ParameterSize,
        [property: JsonPropertyName("quantization_level")] string? QuantizationLevel);
}
