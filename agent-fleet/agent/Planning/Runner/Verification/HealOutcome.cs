namespace AgentFleet;

/// <summary>
/// What the healing of a check decided: the check was changed, the step is parked, or the round goes on with the
/// check as it is.
/// </summary>
internal enum HealKind
{
    /// <summary>The check was changed, so the step runs it again.</summary>
    Healed,
    /// <summary>The fleet could not change the check, so the step is parked.</summary>
    Park,
    /// <summary>Nothing was changed; the round goes on with the check as it is.</summary>
    Continue
}

/// <summary>The result of a heal attempt: what the fleet decided, and the reason shown when the step parks.</summary>
internal sealed record HealOutcome(HealKind Kind, string? Reason = null);
