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
    public bool SameAsPrevious => PreviousSignature is not null && Signature.Size > 0 &&
        string.Equals(PreviousSignature, Signature.Value, StringComparison.Ordinal);

    // Where git could not tell, an edit tool call stands for "changed something". Lock files and build caches do not count.
    public bool Changed => FilesKnown ? MeaningfulFiles.Count > 0 : EditToolCalled;

    public bool NoOp => !EditToolCalled && !Changed;

    public bool Stall => SameAsPrevious && !Changed;

    public bool NoChange => NoOp || Stall;
}
