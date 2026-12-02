namespace AgentFleet;

/// <summary>The update one Ollama address is to get: how it is applied, the version it runs now and the release it is updated to.</summary>
internal sealed record OllamaUpdateTarget(string Method, string FromVersion, OllamaRelease Release);
