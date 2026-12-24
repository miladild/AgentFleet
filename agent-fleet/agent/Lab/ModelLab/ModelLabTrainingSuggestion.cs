using System.Text.Json.Serialization;

namespace AgentFleet;

/// <summary>The settings a suggestion changes. One it leaves alone is null and is not in the JSON.</summary>
internal sealed record ModelLabSettingChanges(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? MaxSeqLength = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? BatchSize = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? IncludeBaseline = null);

/// <summary>A failure the lab recognises: its code, what went wrong in plain words, and the settings that would avoid it (none when no setting does).</summary>
internal sealed record ModelLabSuggestion(string Code, string Text, ModelLabSettingChanges Changes)
{
    /// <summary>The graphics card had too little memory.</summary>
    public const string OutOfMemory = "out-of-memory";

    /// <summary>Every example was longer than the longest length allowed.</summary>
    public const string AllTooLong = "all-too-long";

    /// <summary>A drive was full.</summary>
    public const string DiskFull = "disk-full";

    // Below this length most examples would be left out, so the number learned from at once is lowered instead.
    private const int ShortestSuggestedLength = 512;

    private static readonly string[] OutOfMemoryWords = ["out of memory", "out of gpu memory"];
    private static readonly string[] AllTooLongWords = ["every example is longer than"];
    private static readonly string[] DiskFullWords = ["no space left on device", "not enough space on the disk", "disk quota exceeded"];

    /// <summary>What to change after a job failed with this message, or null when the lab does not know the failure.</summary>
    /// <param name="error">The message the job failed with.</param>
    /// <param name="settings">The settings the job ran with.</param>
    /// <param name="runKind">The run that failed: baseline or trained; null when it is not known.</param>
    public static ModelLabSuggestion? For(string? error, ModelLabTrainingSettings settings, string? runKind)
    {
        if (Says(error, OutOfMemoryWords)) return ForMemory(settings, runKind);
        if (Says(error, AllTooLongWords)) return ForLength(settings);
        return Says(error, DiskFullWords)
            ? new ModelLabSuggestion(DiskFull, "A drive was full. Free some space, or choose a smaller model, then start the job again.", new ModelLabSettingChanges())
            : null;
    }

    private static bool Says(string? error, string[] words) =>
        error is not null && words.Any(word => error.Contains(word, StringComparison.OrdinalIgnoreCase));

    private static ModelLabSuggestion ForMemory(ModelLabTrainingSettings settings, string? runKind)
    {
        if (runKind == ModelLabTrainingService.BaselineKind)
        {
            // The untouched copy learns nothing, so neither the examples nor their number changes what it needs.
            return new ModelLabSuggestion(OutOfMemory,
                "The untouched copy of the model did not fit in memory. Leave it out. Your model can still be made, but this page cannot compare it with the original.",
                new ModelLabSettingChanges(IncludeBaseline: false));
        }

        if (settings.MaxSeqLength > ShortestSuggestedLength)
        {
            int length = Math.Max(ShortestSuggestedLength, settings.MaxSeqLength / 2);
            return new ModelLabSuggestion(OutOfMemory,
                $"The graphics card had too little memory. Allow examples of {length} tokens at most; longer ones are left out.",
                new ModelLabSettingChanges(MaxSeqLength: length));
        }

        if (settings.BatchSize > 1)
        {
            int batch = settings.BatchSize / 2;
            return new ModelLabSuggestion(OutOfMemory, $"The graphics card had too little memory. Learn from {batch} at a time.", new ModelLabSettingChanges(BatchSize: batch));
        }

        return new ModelLabSuggestion(OutOfMemory, "The graphics card had too little memory, and the settings are as small as they go. Choose a smaller model.", new ModelLabSettingChanges());
    }

    private static ModelLabSuggestion ForLength(ModelLabTrainingSettings settings)
    {
        int length = Math.Min(ModelLabTrainingService.LongestSequence, settings.MaxSeqLength * 2);
        return length > settings.MaxSeqLength
            ? new ModelLabSuggestion(AllTooLong, $"Every example was longer than {settings.MaxSeqLength} tokens, so there was nothing to learn from. Allow {length} tokens, or shorten the examples.",
                new ModelLabSettingChanges(MaxSeqLength: length))
            : new ModelLabSuggestion(AllTooLong, "Every example was longer than the lab allows. Shorten the examples.", new ModelLabSettingChanges());
    }
}
