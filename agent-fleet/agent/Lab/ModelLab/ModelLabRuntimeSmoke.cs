using System.Text.Json;

namespace AgentFleet;

/// <summary>What the runner wrote to status.json for the test job. Missing fields are null.</summary>
internal sealed record SmokeReport(string? Stage, string? LossMasking, string? GgufPath, string? Error)
{
    /// <summary>The report of a runner that wrote nothing.</summary>
    public static SmokeReport Empty { get; } = new(null, null, null, null);

    /// <summary>Reads the fields of a status.json text. Throws <see cref="JsonException"/> when the text is not JSON.</summary>
    public static SmokeReport Parse(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        return root.ValueKind == JsonValueKind.Object
            ? new SmokeReport(StringOf(root, "stage"), StringOf(root, "lossMasking"), StringOf(root, "ggufPath"), StringOf(root, "error"))
            : Empty;
    }

    private static string? StringOf(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}

/// <summary>
/// The test an environment must pass before it is used: the shipped runner trains Qwen3-0.6B for three steps on eight chat
/// examples, on the answers only, and exports a GGUF file. The settings are small so the test takes minutes, not hours.
/// </summary>
internal static class ModelLabRuntimeSmoke
{
    /// <summary>The base model the test trains.</summary>
    public const string BaseModel = "unsloth/Qwen3-0.6B";

    /// <summary>The example count in the generated dataset.</summary>
    public const int Examples = 8;

    /// <summary>The loss masking the runner must report: the answers only.</summary>
    public const string RequiredLossMasking = "responses-only";

    /// <summary>The job file the runner reads for the test. Its folder is the job folder, which also holds the status and the pid.</summary>
    public static object JobFor(string jobDir, string datasetPath) => new
    {
        jobDir,
        baseModel = BaseModel,
        datasetPath,
        maxSeqLength = 512,
        epochs = 1,
        maxSteps = 3,
        batchSize = 2,
        gradientAccumulation = 1,
        loraR = 8,
        quantization = "q8_0",
        train = true,
    };

    /// <summary>The generated dataset: eight short chat examples, one JSON object per line.</summary>
    public static string Dataset()
    {
        var lines = new List<string>();
        for (int index = 1; index <= Examples; index++)
        {
            var record = new
            {
                messages = new object[]
                {
                    new { role = "user", content = $"Test question {index}: what is {index} plus {index}?" },
                    new { role = "assistant", content = $"The answer to test question {index} is {index + index}." },
                },
            };
            lines.Add(JsonSerializer.Serialize(record));
        }

        return string.Join('\n', lines) + "\n";
    }

    /// <summary>
    /// Why the test failed, or null when it passed. It passes only when the runner exited 0, reached the done stage, trained on
    /// the answers only, and wrote a GGUF file of more than zero bytes.
    /// </summary>
    public static string? FailureOf(int exitCode, SmokeReport report, long? ggufBytes)
    {
        string detail = string.IsNullOrEmpty(report.Error) ? string.Empty : $" {report.Error}";
        if (exitCode != 0) return $"The test run ended with exit code {exitCode}.{detail}";
        if (report.Stage != "done") return $"The test run ended at stage {report.Stage ?? "unknown"}.{detail}";
        if (report.LossMasking != RequiredLossMasking) return $"The test run trained on the whole text, not the answers only ({report.LossMasking ?? "not reported"}).";
        if (string.IsNullOrEmpty(report.GgufPath)) return "The test run made no GGUF file.";
        if (ggufBytes is null or <= 0) return "The GGUF file from the test run is empty or missing.";
        return null;
    }
}
