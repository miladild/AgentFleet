namespace AgentFleet;

/// <summary>The moves the repair ladder can make after a failed round.</summary>
internal enum RepairMove
{
    /// <summary>Stay on this rung: the failure goes back into the same conversation.</summary>
    NextRound,

    /// <summary>Rung 2: the same conversation, now answered by the hub model.</summary>
    ContinueOnHub,

    /// <summary>Rung 3: a new conversation that starts from a brief of what was tried.</summary>
    FreshConversation,

    /// <summary>Every rung has had its rounds.</summary>
    GiveUp
}

/// <summary>The move the repair ladder chose after a failed round, the rung it lands on, and why.</summary>
internal sealed record RepairDecision(RepairMove Move, int ToRung, string Why);
