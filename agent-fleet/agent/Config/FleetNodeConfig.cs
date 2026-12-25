namespace AgentFleet;

/// <summary>
/// The three routing tiers a text node can serve. The triage classifier picks a tier
/// (by choosing a node in it); how many machines sit in each tier, and what they are
/// called, is entirely up to the config.
/// </summary>
internal static class FleetTiers
{
    /// <summary>The tier for the largest models, used for the hardest work.</summary>
    public const string Heavy = "heavy";

    /// <summary>The tier for everyday work, and the tier a text node gets when none is given.</summary>
    public const string Standard = "standard";

    /// <summary>The tier for the smallest and fastest models.</summary>
    public const string Light = "light";

    /// <summary>The three tiers in the order they are listed in the config.</summary>
    public static readonly IReadOnlyList<string> All = [Heavy, Standard, Light];
}

/// <summary>
/// One machine (an Ollama or OpenAI-compatible server) that the fleet can send requests to, with the model it runs
/// and the roles it plays.
/// </summary>
/// <param name="Name">The machine's name: 1 to 32 lowercase letters, digits or hyphens, unique in the config.</param>
/// <param name="Url">The address of the machine's API, ending in /v1.</param>
/// <param name="Model">The model the machine serves.</param>
/// <param name="Purpose">A short plain-words note on what the machine is for.</param>
/// <param name="Tier">
/// heavy, standard or light. Ignored for vision nodes. Missing means standard.
/// </param>
/// <param name="Vision">
/// Handles image requests. Never routed to by the classifier and never used as the
/// fallback, since it cannot serve text-only work with tools.
/// </param>
/// <param name="Fallback">
/// The node that answers when triage fails, when a tool round continues, and when
/// another node is down. Triage itself runs against it. Missing means the first heavy
/// text node, or failing that the first text node.
/// </param>
/// <param name="ContextLength">
/// How many tokens of conversation the model may see (Ollama's num_ctx). Missing means the fleet's default (32768, or
/// FLEET_CONTEXT_LENGTH), capped at what the model supports. Ollama's own default, 4096, is smaller than the fleet's
/// instructions and tool list together, so without this Ollama silently cuts off the start of every request. An OpenAI-style
/// server sizes its own context: there the value, when set, is what long conversations are shortened to.
/// </param>
/// <param name="VisionMode">
/// Vision machines only: "ondemand" (the default when absent), "off" or "always". See NodeVisionMode.
/// </param>
/// <param name="Api">
/// "ollama" (default): Ollama's native API, which is what lets the fleet set the context size. "openai": any
/// OpenAI-compatible server (LM Studio, vLLM, llama.cpp), which gets requests the way it expects and sets its own size.
/// "magnitude": a Magnitude server (URL ending in /inference/v1), which runs the GGUF models Ollama has downloaded,
/// loads a model on the first request for it, and sets its own context size; thinking off is sent as reasoning effort none.
/// "junie": a Junie Local server (URL ending in /v1, port 19239 by default), which asks for a key (FLEET_JUNIE_API_KEY, or
/// read from its own settings for an address on this computer), serves one model that is named by its exact id and loaded
/// on the first request, and sets its own context size; thinking off is sent as reasoning effort none.
/// "strata": a Strata server (URL ending in /v1, port 8080 by default), which serves one model that it loads on the first
/// request, unloads over its own API, and asks for a key (FLEET_STRATA_API_KEY) when it is open to the network. Its context
/// size is set where it is started, so contextLength should say the same figure.
/// </param>
/// <param name="Caveman">Optional concise-response preset: off, lite, full, or ultra.</param>
/// <param name="Ponytail">Optional minimal-coding preset: off, lite, full, or ultra.</param>
/// <param name="Workspace">The SSH workspace on this machine where approved plan work runs. Missing means the machine has none.</param>
/// <param name="Thinking">
/// "off" (default): a model that thinks before it answers is told not to. Measured on a 9B worker: one turn in three
/// spent its whole 4096-token answer on thinking and ended with no tool call and no text, minutes lost on a slow
/// machine. "model": the model's own behaviour, for a machine whose model is better thinking.
/// </param>
/// <param name="OllamaUpdate">
/// Optional: how the web UI may update Ollama on this machine. Missing means it cannot, and the UI shows the manual steps.
/// </param>
/// <param name="AttemptMinutes">
/// Optional: the longest one plan-step attempt whose model runs on this machine may take, in minutes (5 to 240). Missing means
/// the fleet-wide limit (limits.attemptMinutes, then FLEET_PLAN_ATTEMPT_MINUTES, then 30). A slow machine can be given more time
/// without giving every machine more.
/// </param>
/// <param name="EngineInstall">
/// Optional: whether the fleet may install and remove inference engines on this machine. Missing means it may not. Set only in the file.
/// </param>
/// <param name="FreeGraphicsMemoryMiB">
/// Optional, for a machine on the backend's own computer: how many MiB of graphics memory must be free before its model is loaded. For an
/// Ollama, what its own models hold counts as free. Missing means a general rule (see GraphicsCardGuard.Memory.cs). Set only in the file.
/// </param>
internal sealed record FleetNodeConfig(
    string Name,
    string Url,
    string Model,
    string Purpose,
    string? Tier = null,
    bool Vision = false,
    bool Fallback = false,
    int? ContextLength = null,
    string? Api = null,
    string? Caveman = null,
    string? Ponytail = null,
    FleetWorkerWorkspaceConfig? Workspace = null,
    string? Thinking = null,
    string? VisionMode = null,
    FleetOllamaUpdateConfig? OllamaUpdate = null,
    int? AttemptMinutes = null,
    FleetEngineInstallConfig? EngineInstall = null,
    int? FreeGraphicsMemoryMiB = null);

/// <summary>SSH workspace for approved plan work. Configure only a dedicated, non-admin worker account.</summary>
internal sealed record FleetWorkerWorkspaceConfig(
    string Host,
    string User,
    string KeyPath,
    string HostKey,
    string Root,
    string Platform,
    int Port = 22);
