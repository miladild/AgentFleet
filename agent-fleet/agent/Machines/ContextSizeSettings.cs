namespace AgentFleet;

/// <summary>What the context-size client needs for one model on one node: the model, the largest window allowed, whether thinking is switched off, the window fitter and the node's name.</summary>
internal sealed record ContextSizeSettings(
    string Model,
    int Maximum,
    bool ThinkingOff = false,
    IContextWindowFitter? Fitter = null,
    string? NodeName = null);
