namespace AgentFleet;

/// <summary>
/// What the context-size client needs for one model on one node: the model, the largest window allowed, whether thinking is switched
/// off, the window fitter, the node's name, and whether the model must run on the processor alone (every request then asks Ollama for
/// no graphics layers, num_gpu 0, so the model never takes memory from an engine that needs the card to itself).
/// </summary>
internal sealed record ContextSizeSettings(
    string Model,
    int Maximum,
    bool ThinkingOff = false,
    IContextWindowFitter? Fitter = null,
    string? NodeName = null,
    bool ProcessorOnly = false);
