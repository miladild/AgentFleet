namespace AgentFleet;

/// <summary>What one round did, as the repair ladder reads it.</summary>
internal sealed record RoundOutcome(
    FailureClass Class,
    FailureFingerprint Signature,
    string? PreviousSignature,
    IReadOnlyList<string> ChangedFiles,
    IReadOnlyList<string> MeaningfulFiles,
    bool FilesKnown,
    bool EditToolCalled)
{
    /// <summary>Whether the failure signature is the same as the previous round's, so the same failure came back.</summary>
    public bool SameAsPrevious => PreviousSignature is not null && Signature.Size > 0 &&
        string.Equals(PreviousSignature, Signature.Value, StringComparison.Ordinal);

    /// <summary>
    /// Whether the round changed a file that counts as progress. Where git cannot tell, an edit tool call stands for a
    /// change. Lock files and build caches do not count.
    /// </summary>
    public bool Changed => FilesKnown ? MeaningfulFiles.Count > 0 : EditToolCalled;

    /// <summary>Whether the round neither called an edit tool nor changed a file.</summary>
    public bool NoOp => !EditToolCalled && !Changed;

    /// <summary>Whether the round repeated the previous failure without changing a file.</summary>
    public bool Stall => SameAsPrevious && !Changed;

    /// <summary>Whether the round made no progress: it changed nothing, or it stalled.</summary>
    public bool NoChange => NoOp || Stall;
}
