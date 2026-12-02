namespace AgentFleet;

/// <summary>How a finished step was verified: the check's event in the record, the node it ran on, and whether the user skipped it without running the check.</summary>
internal sealed record StepDoneEvidence(long? VerificationEventId, string? Node, bool Skipped = false);
