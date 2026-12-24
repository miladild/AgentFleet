namespace AgentFleet;

/// <summary>What the page needs to know about a base model to estimate memory, time and disk space.</summary>
/// <param name="WeightsB">Billions of weights.</param>
/// <param name="Layers">The number of layers.</param>
/// <param name="Width">The width of one layer.</param>
/// <param name="LoraWidths">The summed widths of the parts of one layer that the learned part attaches to.</param>
/// <param name="ContextBytesPerToken">Bytes of conversation memory for one token of context.</param>
/// <param name="TokensPerSecond">Tokens learned from in one second: an assumption until a run was measured.</param>
internal sealed record ModelLabModelSize(
    double WeightsB,
    int Layers,
    int Width,
    int LoraWidths,
    int ContextBytesPerToken,
    int TokensPerSecond);

/// <summary>The sizes of the base models the lab lists, from their published configuration files. The speeds are assumptions.</summary>
internal static class ModelLabModelSizes
{
    private static readonly Dictionary<string, ModelLabModelSize> ByBase = new(StringComparer.Ordinal)
    {
        ["unsloth/Qwen3.5-4B"] = new(WeightsB: 4, Layers: 32, Width: 2560, LoraWidths: 55808, ContextBytesPerToken: 32768, TokensPerSecond: 2400),
        ["unsloth/Qwen3.5-9B"] = new(WeightsB: 9, Layers: 32, Width: 4096, LoraWidths: 75776, ContextBytesPerToken: 32768, TokensPerSecond: 1200),
        ["unsloth/Qwen3-8B"] = new(WeightsB: 8, Layers: 36, Width: 4096, LoraWidths: 75776, ContextBytesPerToken: 147456, TokensPerSecond: 1400),
        ["unsloth/Qwen3-0.6B"] = new(WeightsB: 0.6, Layers: 28, Width: 1024, LoraWidths: 18944, ContextBytesPerToken: 114688, TokensPerSecond: 9000),
    };

    /// <summary>The size of the base with the given id, or null when the lab has no figures for it.</summary>
    public static ModelLabModelSize? Find(string? baseId) => baseId is null ? null : ByBase.GetValueOrDefault(baseId);
}
