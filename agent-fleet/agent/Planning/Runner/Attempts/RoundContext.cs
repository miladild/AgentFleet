namespace AgentFleet;

/// <summary>The conversation a model call belongs to, and where on the repair ladder it is.</summary>
/// <param name="Session">The model session the call is made in.</param>
/// <param name="Rung">The repair-ladder rung the call is on.</param>
/// <param name="Round">The round number within the rung.</param>
/// <param name="RepairMessage">The follow-up to send; null when the conversation has to be told the whole task.</param>
/// <param name="Brief">What the rounds before this conversation tried, for a fresh conversation after them.</param>
/// <param name="BriefIsPacket">True when the brief is a context packet rather than plain text.</param>
/// <param name="Rewrite">True when the call asks the model for whole files (see FileRewrite).</param>
/// <param name="VerifyOnly">True for a round that makes no model call, because the corrected test already passes the check.</param>
internal sealed record RoundContext(IStepSession Session, int Rung, int Round, string? RepairMessage = null, string? Brief = null,
    bool BriefIsPacket = false, bool Rewrite = false, bool VerifyOnly = false);
