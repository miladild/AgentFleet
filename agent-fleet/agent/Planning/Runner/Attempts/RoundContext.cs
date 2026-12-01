namespace AgentFleet;

/// <summary>The conversation a model call belongs to, and where on the repair ladder it is.</summary>
/// <param name="RepairMessage">The follow-up to send; null when the conversation has to be told the whole task.</param>
/// <param name="Brief">What the rounds before this conversation tried, for a fresh conversation after them.</param>
internal sealed record RoundContext(IStepSession Session, int Rung, int Round, string? RepairMessage = null, string? Brief = null,
    bool BriefIsPacket = false, bool Rewrite = false, bool VerifyOnly = false);
