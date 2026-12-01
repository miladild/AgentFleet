namespace AgentFleet;

/// <summary>How a repair packet is sized and whether it names the step's text: the token budget, and the step's text when shown.</summary>
internal sealed record PacketOptions(int MaxTokens, bool ShowStep = true);
