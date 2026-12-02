
namespace AgentFleet;

/// <summary>A model to suggest: its name, its approximate download size, why it fits, and whether it is the first choice.</summary>
internal sealed record ModelSuggestion(string Model, double? DownloadGb, string Why, bool Recommended);

/// <summary>Which models to suggest for which hardware. The same ladder the setup scripts use.</summary>
internal static class ModelAdvisor
{
    /// <summary>The small routing model the setup suggests for choosing a machine for each message.</summary>
    public const string DefaultTriageModel = "llama3.2:latest";

    // Approximate download sizes from the Ollama library, to show before someone starts a download.
    private static readonly Dictionary<string, double> DownloadSizes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["qwen3-coder:30b"] = 19,
        ["qwen2.5-coder:32b"] = 20,
        ["qwen2.5-coder:14b"] = 9.0,
        ["qwen2.5-coder:7b"] = 4.7,
        ["qwen2.5-coder:latest"] = 4.7,
        ["qwen2.5-coder:3b"] = 1.9,
        ["qwen2.5-coder:1.5b"] = 1.0,
        ["llama3.2:latest"] = 2.0,
        ["llama3.2:3b"] = 2.0,
        ["llama3.2:1b"] = 1.3,
        ["qwen2.5:1.5b"] = 1.0,
        ["qwen2.5vl:7b"] = 6.0,
        ["llava:7b"] = 4.7,
    };

    /// <summary>The approximate download size in GB of a model, or null when the size is not known.</summary>
    public static double? DownloadGb(string model) =>
        DownloadSizes.TryGetValue(model.Contains(':') ? model : $"{model}:latest", out double gb) ? gb : null;

    /// <summary>The coding models to suggest for this hardware, best first; the first one is the recommended choice.</summary>
    public static IReadOnlyList<ModelSuggestion> ForCoding(HardwareInfo hardware)
    {
        double gpu = hardware.ModelMemoryGb;
        string memory = hardware.VramGb > 0
            ? $"{hardware.VramGb:0.#} GB of graphics memory"
            : hardware.UnifiedMemory ? $"{hardware.RamGb:0} GB of shared memory" : $"{hardware.RamGb:0} GB of memory and no large graphics card";

        (string Model, string Why)[] ladder =
            gpu >= 22 ? [("qwen3-coder:30b", $"The strongest that fits in {memory}."), ("qwen2.5-coder:14b", "Faster, a little less capable."), ("qwen2.5-coder:7b", "Quick and small.")]
            : gpu >= 11 ? [("qwen2.5-coder:14b", $"Fits in {memory}."), ("qwen2.5-coder:7b", "Faster, less capable."), ("qwen2.5-coder:3b", "Smallest and quickest.")]
            : gpu >= 6 || hardware.RamGb >= 16 ? [("qwen2.5-coder:7b", gpu >= 6 ? $"Fits in {memory}." : $"Runs on the processor with {memory}: it works, just slower."), ("qwen2.5-coder:3b", "Quicker on a modest machine."), ("qwen2.5-coder:14b", "More capable, noticeably slower here.")]
            : [("qwen2.5-coder:3b", $"Suits {memory}."), ("qwen2.5-coder:1.5b", "Smallest; fine for quick questions."), ("qwen2.5-coder:7b", "More capable, slow on this machine.")];

        return ladder.Select((entry, index) => new ModelSuggestion(entry.Model, DownloadGb(entry.Model), entry.Why, index == 0)).ToList();
    }
}
