namespace AgentFleet;

/// <summary>
/// The model conversation of one step, kept open between its rounds and attempts so that each round continues the exchange
/// before it instead of starting cold.
/// </summary>
internal sealed partial class StepRunner
{
    /// <summary>
    /// The conversation a step's rounds run in: the session that answers, the session of a whole-file rewrite (opened apart and
    /// dropped after it), the workspace the conversation is held on, whether the attempt's conversation is over, and the rounds
    /// of the attempt that were not charged to the rung.
    /// </summary>
    private sealed class StepConversation(IStepSession? session)
    {
        public IStepSession? Session { get; set; } = session;

        public IStepSession? RewriteSession { get; set; }

        public string? Workspace { get; set; }

        /// <summary>Whether the attempt's conversation has ended. Each attempt starts with it open.</summary>
        public bool Over { get; set; }

        /// <summary>Rounds of the attempt whose check hit an infrastructure outcome and were not charged to the rung (see StuckGuardEnabled).</summary>
        public int UnchargedRounds { get; set; }
    }
}
