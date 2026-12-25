using System.Globalization;

namespace AgentFleet;

/// <summary>
/// One machine as the backend uses it: the config entry with its endpoint checked and its style and thinking
/// settings normalized.
/// </summary>
internal sealed record FleetNodeDefinition(
    string Name,
    Uri OpenAiEndpoint,
    string Model,
    string Purpose,
    string? Tier,
    bool Vision,
    bool Fallback,
    int? ContextLength = null,
    string? Api = null,
    string Caveman = AgentStylePrompt.Off,
    string Ponytail = AgentStylePrompt.Off,
    FleetWorkerWorkspaceConfig? Workspace = null,
    string Thinking = NodeThinking.Off,
    string VisionMode = NodeVisionMode.OnDemand,
    int? FreeGraphicsMemoryMiB = null)
{
    /// <summary>A vision machine the owner turned off: nothing contacts it (see NodeVisionMode).</summary>
    public bool IsTurnedOff => Vision && VisionMode == NodeVisionMode.Off;

    /// <summary>The machine's Ollama root, http://host:11434/, for the native API.</summary>
    public Uri OllamaRoot => OllamaAddress.RootOf(OpenAiEndpoint);

    /// <summary>The machine's model list address, used by the health probe.</summary>
    public Uri TagsEndpoint => OllamaAddress.Endpoint(OllamaRoot, OllamaAddress.TagsPath);

    /// <summary>The OpenAI-compatible model list, /v1/models (or /inference/v1/models on Magnitude).</summary>
    public Uri ModelsEndpoint => new(OpenAiEndpoint.ToString().TrimEnd('/') + "/models");

    /// <summary>True for a Magnitude server (see NodeApi).</summary>
    public bool IsMagnitude => NodeApi.IsMagnitude(Api);

    /// <summary>True for a Junie Local server (see NodeApi).</summary>
    public bool IsJunie => NodeApi.IsJunie(Api);

    /// <summary>True for a Strata server (see NodeApi).</summary>
    public bool IsStrata => NodeApi.IsStrata(Api);

    /// <summary>True for a server that runs one model at a time and loads it on the first request: Magnitude, Junie Local and Strata.</summary>
    public bool HoldsOneModel => NodeApi.HoldsOneModel(Api);

    /// <summary>True for a server that says whether its model is loaded and whether it is busy: Junie Local and Strata.</summary>
    public bool ReportsActivity => NodeApi.ReportsActivity(Api);

    /// <summary>True for Ollama's native API: the only kind whose context size, loaded models and fit the fleet manages.</summary>
    public bool IsOllama => NodeApi.IsOllama(Api);

    /// <summary>True when the node is reached through the OpenAI-compatible chat API (an OpenAI-compatible server, Magnitude, Junie Local or Strata).</summary>
    public bool SpeaksOpenAi => NodeApi.SpeaksOpenAi(Api);
}

/// <summary>
/// Holds the machines the backend talks to. Their identity and model data come from FleetConfigStore
/// (fleet.config.json); this class turns them into FleetNodeDefinition values. It also holds the network
/// timeout settings, which stay plain environment-variable settings because they are not edited from the UI.
/// </summary>
internal sealed class FleetOptions
{
    private volatile IReadOnlyList<FleetNodeDefinition> _nodes;

    private FleetOptions(
        IReadOnlyList<FleetNodeDefinition> nodes,
        TimeSpan networkTimeout,
        TimeSpan healthProbeTimeout,
        TimeSpan healthCacheDuration)
    {
        _nodes = nodes;
        NetworkTimeout = networkTimeout;
        HealthProbeTimeout = healthProbeTimeout;
        HealthCacheDuration = healthCacheDuration;
    }

    /// <summary>The machines as currently configured. Replaced as a whole when the config is saved.</summary>
    public IReadOnlyList<FleetNodeDefinition> Nodes => _nodes;

    /// <summary>How long a request to a machine may wait for its reply. From FLEET_NETWORK_TIMEOUT_SECONDS; default 900 seconds.</summary>
    public TimeSpan NetworkTimeout { get; }

    /// <summary>How long a health check waits for a machine to answer. From FLEET_HEALTH_PROBE_TIMEOUT_SECONDS; default 3 seconds.</summary>
    public TimeSpan HealthProbeTimeout { get; }

    /// <summary>How long a health result is reused before the machine is checked again. From FLEET_HEALTH_CACHE_SECONDS; default 10 seconds.</summary>
    public TimeSpan HealthCacheDuration { get; }

    /// <summary>Returns the machine with this name.</summary>
    /// <param name="name">The machine's name in the config.</param>
    /// <exception cref="InvalidOperationException">Thrown when no machine or more than one has the name.</exception>
    public FleetNodeDefinition GetNode(string name) =>
        Nodes.Single(node => string.Equals(node.Name, name, StringComparison.Ordinal));

    /// <summary>Finds the machine with this name without throwing.</summary>
    /// <param name="name">The machine's name in the config.</param>
    /// <param name="node">The machine when found; null otherwise.</param>
    /// <returns>True when a machine with this name exists.</returns>
    public bool TryGetNode(string name, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out FleetNodeDefinition? node)
    {
        node = Nodes.FirstOrDefault(candidate => string.Equals(candidate.Name, name, StringComparison.Ordinal));
        return node is not null;
    }

    /// <summary>
    /// Takes the machines from a saved config. Everything built from them (the health probes, the plan
    /// runner, a rebuilt router) sees the new list from the next time it looks.
    /// </summary>
    public IReadOnlyList<FleetNodeDefinition> ReplaceNodes(FleetConfig config)
    {
        List<FleetNodeDefinition> nodes = [.. config.Nodes.Select(ToDefinition)];
        _nodes = nodes;
        return nodes;
    }

    /// <summary>Builds the options from the config store's current config and the network timeout settings.</summary>
    /// <param name="configuration">The app configuration, read for the timeout settings.</param>
    /// <param name="configStore">The store whose current config supplies the machines.</param>
    public static FleetOptions Load(IConfiguration configuration, FleetConfigStore configStore)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(configStore);

        IReadOnlyList<FleetNodeDefinition> nodes = [.. configStore.Current.Nodes.Select(ToDefinition)];

        return new FleetOptions(
            nodes,
            // A planning turn on the heavy model can legitimately generate a long structured plan, and Ollama sends nothing
            // while it writes a tool call (a whole file in write_file), so one reply can be silent for as long as it takes to
            // generate 4096 tokens: 6 minutes on a worker that makes 11 tokens a second (measured), and then everything it
            // wrote is lost. 300 seconds cut exactly that; 900 holds 4096 tokens down to about 4.5 tokens a second.
            ReadDuration(configuration, "FLEET_NETWORK_TIMEOUT_SECONDS", 900, minimum: 10, maximum: 900),
            ReadDuration(configuration, "FLEET_HEALTH_PROBE_TIMEOUT_SECONDS", 3, minimum: 1, maximum: 30),
            ReadDuration(configuration, "FLEET_HEALTH_CACHE_SECONDS", 10, minimum: 1, maximum: 300));
    }

    private static FleetNodeDefinition ToDefinition(FleetNodeConfig config)
    {
        Uri normalizedEndpoint = NormalizedEndpoint(config);
        if (string.IsNullOrWhiteSpace(config.Model))
        {
            throw new InvalidOperationException($"Node '{config.Name}' must have a model.");
        }

        return new FleetNodeDefinition(
            config.Name,
            normalizedEndpoint,
            config.Model.Trim(),
            config.Purpose,
            config.Tier,
            config.Vision,
            config.Fallback,
            config.ContextLength,
            config.Api,
            AgentStylePrompt.Normalize(config.Caveman),
            AgentStylePrompt.Normalize(config.Ponytail),
            config.Workspace,
            NodeThinking.Normalize(config.Thinking),
            NodeVisionMode.Normalize(config.VisionMode),
            config.FreeGraphicsMemoryMiB);
    }

    // The node's endpoint rebuilt as the bare API root (/v1, or /inference/v1 for Magnitude), so the routes built from it never
    // carry a stray query or fragment.
    private static Uri NormalizedEndpoint(FleetNodeConfig config)
    {
        string path = NodeApi.PathFor(config.Api);
        if (!Uri.TryCreate(config.Url, UriKind.Absolute, out Uri? endpoint) || !IsPlainApiEndpoint(endpoint, path))
        {
            throw new InvalidOperationException(
                $"Node '{config.Name}' has an invalid endpoint '{config.Url}' - must be an absolute HTTP(S) URL ending in {path}.");
        }

        return new UriBuilder(endpoint)
        {
            Path = path,
            Query = string.Empty,
            Fragment = string.Empty
        }.Uri;
    }

    private static bool IsPlainApiEndpoint(Uri endpoint, string path) =>
        endpoint.Scheme is "http" or "https" &&
        !string.IsNullOrWhiteSpace(endpoint.Host) &&
        string.IsNullOrEmpty(endpoint.UserInfo) &&
        string.IsNullOrEmpty(endpoint.Query) &&
        string.IsNullOrEmpty(endpoint.Fragment) &&
        string.Equals(endpoint.AbsolutePath.TrimEnd('/'), path, StringComparison.OrdinalIgnoreCase);

    private static TimeSpan ReadDuration(
        IConfiguration configuration,
        string key,
        int defaultSeconds,
        int minimum,
        int maximum)
    {
        string? rawValue = configuration[key];
        if (string.IsNullOrWhiteSpace(rawValue))
        {
            return TimeSpan.FromSeconds(defaultSeconds);
        }

        if (!int.TryParse(rawValue, NumberStyles.None, CultureInfo.InvariantCulture, out int seconds) ||
            seconds < minimum ||
            seconds > maximum)
        {
            throw new InvalidOperationException(
                $"{key} must be an integer between {minimum} and {maximum} seconds.");
        }

        return TimeSpan.FromSeconds(seconds);
    }
}
