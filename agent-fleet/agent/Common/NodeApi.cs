using System.Net;
using System.Net.Http.Headers;

namespace AgentFleet;

/// <summary>
/// The kinds of server a machine entry can point at, and what each one allows. Ollama's native API is the default and the only
/// one the fleet can manage (context size, loaded models, fit measurements, the model lab). The others are reached through
/// the OpenAI-compatible chat API, which sets its own context size.
/// </summary>
internal static class NodeApi
{
    /// <summary>Ollama's native API (the default when a node names none).</summary>
    public const string Ollama = "ollama";

    /// <summary>Any OpenAI-compatible server, such as LM Studio, vLLM or llama.cpp.</summary>
    public const string OpenAi = "openai";

    /// <summary>
    /// A Magnitude server: OpenAI-compatible chat at /inference/v1, a model list there with each model's id and its Ollama name,
    /// a model loaded on the first request for it, and thinking that is on unless a request turns it off.
    /// </summary>
    public const string Magnitude = "magnitude";

    /// <summary>
    /// A Junie Local server: OpenAI-compatible chat at /v1 behind a key, one model that is named by its exact id, loaded on the
    /// first request for it and unloaded again after it has been idle, and thinking that is off unless a request turns it on.
    /// </summary>
    public const string Junie = "junie";

    /// <summary>
    /// A Strata server: OpenAI-compatible chat at /v1, one model that is loaded on the first request for it and can be unloaded
    /// over its own API, and a key when it is reachable from the network.
    /// </summary>
    public const string Strata = "strata";

    /// <summary>The path a Magnitude server serves its OpenAI-compatible API under.</summary>
    public const string MagnitudePath = "/inference/v1";

    /// <summary>The path an Ollama, Junie Local or other OpenAI-compatible server serves its API under.</summary>
    public const string OpenAiPath = "/v1";

    /// <summary>Every value a node's api setting may have.</summary>
    public static readonly IReadOnlyList<string> All = [Ollama, OpenAi, Magnitude, Junie, Strata];

    /// <summary>True for Ollama's native API, which is also what a node with no api setting uses.</summary>
    public static bool IsOllama(string? api) => string.IsNullOrWhiteSpace(api) || Is(api, Ollama);

    /// <summary>True for a Magnitude server.</summary>
    public static bool IsMagnitude(string? api) => Is(api, Magnitude);

    /// <summary>True for a Junie Local server.</summary>
    public static bool IsJunie(string? api) => Is(api, Junie);

    /// <summary>True for a Strata server.</summary>
    public static bool IsStrata(string? api) => Is(api, Strata);

    /// <summary>True for a server that keeps the part of a prompt that a request marks as lasting ("strata_prefix").</summary>
    public static bool KeepsMarkedPrefix(string? api) => IsStrata(api) || IsJunie(api);

    /// <summary>
    /// True for a server that runs one model at a time, loads it on the first request for it and gives its memory back when it has
    /// been idle: Magnitude, Junie Local and Strata. Asking such a server a routine question would load a model of many gigabytes just to
    /// ask, so a health check reads its model list instead, and its small helper models and downloads stay with the Ollama beside it.
    /// </summary>
    public static bool HoldsOneModel(string? api) => IsMagnitude(api) || IsJunie(api) || IsStrata(api);

    /// <summary>
    /// True for a server that says at /v1/status whether its model is loaded and whether it is busy, and that turns a request away with
    /// 503 or 429 while it cannot take one: Junie Local and Strata.
    /// </summary>
    public static bool ReportsActivity(string? api) => IsJunie(api) || IsStrata(api);

    /// <summary>The kind an api setting means, as one of <see cref="All"/>; a value that is none of them is an OpenAI-compatible server.</summary>
    public static string KindOf(string? api) => IsOllama(api) ? Ollama : All.FirstOrDefault(kind => Is(api, kind)) ?? OpenAi;

    /// <summary>True when the node is reached through the OpenAI-compatible chat API: an OpenAI-compatible server, Magnitude, Junie Local or Strata.</summary>
    public static bool SpeaksOpenAi(string? api) => !IsOllama(api);

    /// <summary>The API path a node of this kind is served under: /inference/v1 for Magnitude, /v1 otherwise.</summary>
    public static string PathFor(string? api) => IsMagnitude(api) ? MagnitudePath : OpenAiPath;

    /// <summary>True when the address is a Magnitude API address (its path is /inference/v1).</summary>
    public static bool IsMagnitudeAddress(Uri address) =>
        string.Equals(address.AbsolutePath.TrimEnd('/'), MagnitudePath, StringComparison.OrdinalIgnoreCase);

    /// <summary>The engine's name as it is written in messages to the owner.</summary>
    public static string LabelOf(string? api) =>
        IsMagnitude(api) ? "Magnitude" : IsJunie(api) ? "Junie Local" : IsStrata(api) ? "Strata" : IsOllama(api) ? "Ollama" : "The OpenAI-compatible server";

    /// <summary>The reasoning effort that tells a server to answer without thinking first.</summary>
    public const string ReasoningOff = "none";

    /// <summary>The environment setting that holds the key a Magnitude server with network access asks for.</summary>
    public const string MagnitudeKeyVariable = "FLEET_MAGNITUDE_API_KEY";

    /// <summary>The environment setting that holds the key Junie Local's gateway asks for.</summary>
    public const string JunieKeyVariable = "FLEET_JUNIE_API_KEY";

    /// <summary>The environment setting that names Junie Local's own settings file, for when it is not in its usual place.</summary>
    public const string JunieSettingsVariable = "FLEET_JUNIE_SETTINGS";

    /// <summary>The environment setting that holds the key a Strata server with network access asks for.</summary>
    public const string StrataKeyVariable = "FLEET_STRATA_API_KEY";

    /// <summary>True for a server that asks for a key: Magnitude and Strata with network access, and Junie Local, which always does.</summary>
    public static bool TakesKey(string? api) => HoldsOneModel(api);

    /// <summary>What the owner can do when a server of this kind refuses the key, as a sentence for a message. No key, address or setting value is in it.</summary>
    public static string KeyAdvice(string? api) =>
        IsJunie(api)
            ? $"Set {JunieKeyVariable} for the fleet's backend, or give the machine the address on this computer (127.0.0.1 or localhost) and port in Junie Local's own settings, from which the fleet reads the key."
            : $"Set {(IsStrata(api) ? StrataKeyVariable : MagnitudeKeyVariable)} for the fleet's backend.";

    /// <summary>
    /// The key to send to a server of this kind at this address, or null when there is none. It is kept in an environment setting
    /// so it is never written into the config file. Junie Local on this computer also has it in its own settings file, which is
    /// read when no setting is made, so nothing needs copying; a key found there goes only to this computer's own address
    /// (127.0.0.1, ::1 or localhost) on the port that file says the gateway listens on, never to another host or another port.
    /// A Magnitude server on its own computer needs none.
    /// </summary>
    /// <param name="api">The node's api setting.</param>
    /// <param name="address">The address the request goes to.</param>
    public static string? KeyFor(string? api, Uri? address)
    {
        if (IsMagnitude(api))
        {
            return FromEnvironment(MagnitudeKeyVariable);
        }

        if (IsStrata(api))
        {
            return FromEnvironment(StrataKeyVariable);
        }

        if (!IsJunie(api))
        {
            return null;
        }

        return FromEnvironment(JunieKeyVariable) ?? (address is not null && IsThisComputer(address.Host) ? JunieSettings.KeyForPort(address.Port) : null);
    }

    /// <summary>Adds the key to a request for a node of this kind, when its kind takes one and one is set.</summary>
    public static HttpRequestMessage WithKey(HttpRequestMessage request, string? api)
    {
        if (KeyFor(api, request.RequestUri) is { } key)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        }

        return request;
    }

    /// <summary>
    /// Takes the engine key settings out of the environment a command is started with. A command a model runs inherits the backend's
    /// environment, and the keys the fleet uses to reach its own engines are not for it.
    /// </summary>
    /// <param name="environment">The start information's environment, a copy of the backend's own.</param>
    public static void RemoveKeys(IDictionary<string, string?> environment)
    {
        environment.Remove(MagnitudeKeyVariable);
        environment.Remove(JunieKeyVariable);
        environment.Remove(StrataKeyVariable);
    }

    /// <summary>The port a Magnitude server listens on unless it was given another one.</summary>
    public const int MagnitudePort = 10100;

    /// <summary>Ollama's default port, where the Ollama beside a Magnitude, Junie Local or Strata server listens.</summary>
    public const int OllamaPort = 11434;

    /// <summary>
    /// The Ollama /v1 address on the same computer as a Magnitude, Junie Local or Strata server. Each runs one model at a time, so small
    /// helper models (the triage classifier) and downloads go to that Ollama instead. Ollama serves plain http, also beside an engine
    /// that is reached over https.
    /// </summary>
    public static Uri OllamaBeside(Uri endpoint) =>
        new UriBuilder(Uri.UriSchemeHttp, endpoint.Host, OllamaPort, OpenAiPath).Uri;

    private static string? FromEnvironment(string variable) =>
        Environment.GetEnvironmentVariable(variable)?.Trim() is { Length: > 0 } key ? key : null;

    /// <summary>
    /// True for a host that always means this computer: "localhost" or a loopback address. Uri.Host keeps the brackets of an IPv6
    /// address, so they are taken off first.
    /// </summary>
    /// <param name="host">The host part of an address.</param>
    internal static bool IsThisComputer(string? host) =>
        !string.IsNullOrWhiteSpace(host) &&
        (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) ||
         (IPAddress.TryParse(host.Trim('[', ']'), out IPAddress? address) && IPAddress.IsLoopback(address)));

    private static bool Is(string? api, string expected) =>
        string.Equals(api?.Trim(), expected, StringComparison.OrdinalIgnoreCase);
}
