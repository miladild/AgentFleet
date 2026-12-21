namespace AgentFleet;

/// <summary>
/// The kinds of server a machine entry can point at, and what each one allows. Ollama's native API is the default and the only
/// one the fleet can manage (context size, loaded models, fit measurements, the model lab). The other two are reached through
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

    /// <summary>The path a Magnitude server serves its OpenAI-compatible API under.</summary>
    public const string MagnitudePath = "/inference/v1";

    /// <summary>The path an Ollama or other OpenAI-compatible server serves its API under.</summary>
    public const string OpenAiPath = "/v1";

    /// <summary>Every value a node's api setting may have.</summary>
    public static readonly IReadOnlyList<string> All = [Ollama, OpenAi, Magnitude];

    /// <summary>True for Ollama's native API, which is also what a node with no api setting uses.</summary>
    public static bool IsOllama(string? api) => string.IsNullOrWhiteSpace(api) || Is(api, Ollama);

    /// <summary>True for a Magnitude server.</summary>
    public static bool IsMagnitude(string? api) => Is(api, Magnitude);

    /// <summary>True when the node is reached through the OpenAI-compatible chat API: an OpenAI-compatible server or Magnitude.</summary>
    public static bool SpeaksOpenAi(string? api) => !IsOllama(api);

    /// <summary>The API path a node of this kind is served under: /inference/v1 for Magnitude, /v1 otherwise.</summary>
    public static string PathFor(string? api) => IsMagnitude(api) ? MagnitudePath : OpenAiPath;

    /// <summary>True when the address is a Magnitude API address (its path is /inference/v1).</summary>
    public static bool IsMagnitudeAddress(Uri address) =>
        string.Equals(address.AbsolutePath.TrimEnd('/'), MagnitudePath, StringComparison.OrdinalIgnoreCase);

    /// <summary>The reasoning effort that tells Magnitude to answer without thinking first.</summary>
    public const string MagnitudeReasoningOff = "none";

    /// <summary>The environment setting that holds the key a Magnitude server with network access asks for.</summary>
    public const string MagnitudeKeyVariable = "FLEET_MAGNITUDE_API_KEY";

    /// <summary>
    /// The Magnitude key from the environment, or null when none is set. It is kept in an environment setting so it is never
    /// written into the config file; a Magnitude server reached on its own computer needs none.
    /// </summary>
    public static string? MagnitudeKey() =>
        Environment.GetEnvironmentVariable(MagnitudeKeyVariable) is { Length: > 0 } key ? key.Trim() : null;

    /// <summary>Adds the Magnitude key to a request for a node of this kind, when the node is Magnitude and a key is set.</summary>
    public static HttpRequestMessage WithMagnitudeKey(HttpRequestMessage request, string? api)
    {
        if (IsMagnitude(api) && MagnitudeKey() is { } key)
        {
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", key);
        }

        return request;
    }

    /// <summary>Ollama's default port, where the Ollama beside a Magnitude server listens.</summary>
    public const int OllamaPort = 11434;

    /// <summary>
    /// The Ollama /v1 address on the same computer as a Magnitude server. Magnitude runs the models Ollama downloaded and only one
    /// at a time, so small helper models (the triage classifier) and downloads go to that Ollama instead.
    /// </summary>
    public static Uri OllamaBeside(Uri endpoint) =>
        new UriBuilder(endpoint.Scheme, endpoint.Host, OllamaPort, OpenAiPath).Uri;

    private static bool Is(string? api, string expected) =>
        string.Equals(api?.Trim(), expected, StringComparison.OrdinalIgnoreCase);
}
