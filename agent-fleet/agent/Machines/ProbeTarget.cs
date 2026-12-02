namespace AgentFleet;

/// <summary>One machine a health probe asks: the HTTP client to ask it with, the machine itself, and whether to force the answer-a-question probe.</summary>
internal sealed record ProbeTarget(HttpClient Client, FleetNodeDefinition Node, bool ForceInferenceProbe);
