namespace AgentFleet;

/// <summary>One base model the lab offers: its Hugging Face id, the stock Ollama model with the same chat template, and a note.</summary>
internal sealed record ModelLabTrainingBase(string Id, string StockModel, string Note);

/// <summary>The base models the lab lists on the training page.</summary>
internal static class ModelLabTrainingBases
{
    /// <summary>The listed bases, in the order the page shows them.</summary>
    public static readonly IReadOnlyList<ModelLabTrainingBase> All =
    [
        new("unsloth/Qwen3.5-4B", "qwen3.5:4b", "Smaller and quicker to train."),
        new("unsloth/Qwen3.5-9B", "qwen3.5:9b", "The largest that fits a 16 GB card with 4-bit LoRA."),
        new("unsloth/Qwen3-8B", "qwen3:8b", "A middle size between the two Qwen3.5 models."),
        new("unsloth/Qwen3-0.6B", "qwen3:0.6b", "tiny, for trying the loop"),
    ];

    /// <summary>The listed base with the given id, or null.</summary>
    public static ModelLabTrainingBase? Find(string id) =>
        All.FirstOrDefault(entry => string.Equals(entry.Id, id, StringComparison.Ordinal));
}

/// <summary>The states of a training job. Interrupted is a job a restart found still running.</summary>
internal static class ModelLabTrainingStatus
{
    /// <summary>The job is working.</summary>
    public const string Running = "running";

    /// <summary>Every run finished and every model was registered.</summary>
    public const string Done = "done";

    /// <summary>A run failed.</summary>
    public const string Failed = "failed";

    /// <summary>Stopped on request.</summary>
    public const string Stopped = "stopped";

    /// <summary>A restart found the job still running, so its runner is gone or was ended.</summary>
    public const string Interrupted = "interrupted";
}

/// <summary>The body of a request to start a training job.</summary>
internal sealed record ModelLabTrainingRequest(
    string? BaseModel,
    string? StockModel,
    string? DatasetId,
    string? Name,
    int? Epochs,
    int? MaxSteps,
    double? LearningRate,
    int? MaxSeqLength,
    bool? IncludeBaseline);

/// <summary>A model a training job registered in Ollama: its kind (baseline or trained), name and tools support.</summary>
internal sealed record ModelLabTrainingModel(string Kind, string Name, bool ToolsSupported);

/// <summary>The versions a runner reported: unsloth, torch and llama.cpp. A version that could not be found is null.</summary>
internal sealed record ModelLabTrainingVersions(string? Unsloth, string? Torch, string? LlamaCpp);

/// <summary>
/// A training job as the lab keeps it, including the WSL paths it runs from. The API answers with the view below, which
/// has no paths.
/// </summary>
internal sealed record ModelLabTrainingJob
{
    /// <summary>The job id.</summary>
    public required string Id { get; init; }
    /// <summary>The job name; the models are lab-name and lab-name-base.</summary>
    public required string Name { get; init; }
    /// <summary>The base model id.</summary>
    public required string BaseModel { get; init; }
    /// <summary>The stock Ollama model whose template and parameters the models use.</summary>
    public required string StockModel { get; init; }
    /// <summary>The dataset the job trains on.</summary>
    public required string DatasetId { get; init; }
    /// <summary>running, done, failed, stopped or interrupted.</summary>
    public required string Status { get; init; }
    /// <summary>The stage the job is in.</summary>
    public required string Stage { get; init; }
    /// <summary>The training step reached.</summary>
    public int Step { get; init; }
    /// <summary>The total training steps, when known.</summary>
    public int TotalSteps { get; init; }
    /// <summary>The last training loss, when known.</summary>
    public double? Loss { get; init; }
    /// <summary>The message of a failure, or null.</summary>
    public string? Error { get; init; }
    /// <summary>When the job was started.</summary>
    public required DateTimeOffset CreatedUtc { get; init; }
    /// <summary>When the job ended, or null while it runs.</summary>
    public DateTimeOffset? FinishedUtc { get; init; }
    /// <summary>The models registered by the job.</summary>
    public IReadOnlyList<ModelLabTrainingModel> Models { get; init; } = [];
    /// <summary>The last lines of the runner's output when a run failed, oldest first. Empty otherwise.</summary>
    public IReadOnlyList<string> FailureTail { get; init; } = [];
    /// <summary>The train.log of the run in progress or of the run that failed, as a WSL path, or null before the first run.</summary>
    public string? LogPath { get; init; }
    /// <summary>The versions the runner reported, or null until a run reports them.</summary>
    public ModelLabTrainingVersions? Versions { get; init; }
    /// <summary>Whether an untrained baseline runs first.</summary>
    public bool IncludeBaseline { get; init; }
    /// <summary>True when the baseline GGUF came from the runner's baseline cache instead of a new export.</summary>
    public bool BaselineCached { get; init; }
    /// <summary>The training epochs.</summary>
    public int Epochs { get; init; }
    /// <summary>The most training steps, or 0 for the epochs.</summary>
    public int MaxSteps { get; init; }
    /// <summary>The learning rate.</summary>
    public double LearningRate { get; init; }
    /// <summary>The longest sequence length.</summary>
    public int MaxSeqLength { get; init; }
    /// <summary>The WSL distro the job runs in.</summary>
    public required string Distro { get; init; }
    /// <summary>The WSL home folder.</summary>
    public required string Home { get; init; }
    /// <summary>The job folder inside WSL.</summary>
    public required string JobDir { get; init; }
    /// <summary>The dataset file as a WSL path.</summary>
    public required string DatasetWslPath { get; init; }
    /// <summary>The training script as a WSL path.</summary>
    public required string ScriptWslPath { get; init; }
    /// <summary>The Python the runner uses, as a WSL path. Null for a job saved before versioned environments: its runner uses the legacy venv.</summary>
    public string? PythonWslPath { get; init; }
}

/// <summary>A training job as the API answers it.</summary>
internal sealed record ModelLabTrainingJobView(
    string Id,
    string Name,
    string BaseModel,
    string StockModel,
    string DatasetId,
    string Status,
    string Stage,
    int Step,
    int TotalSteps,
    double? Loss,
    string? Error,
    DateTimeOffset CreatedUtc,
    DateTimeOffset? FinishedUtc,
    IReadOnlyList<ModelLabTrainingModel> Models,
    IReadOnlyList<string> FailureTail,
    string? LogPath,
    int ElapsedSeconds,
    ModelLabTrainingVersions? Versions,
    bool BaselineCached);

/// <summary>One listed base as the API answers it.</summary>
internal sealed record ModelLabTrainingBaseView(string Id, string StockModel, string Note);

/// <summary>Whether training can run on this PC, the reason when it cannot, and the training environment's state (null when WSL did not answer).</summary>
internal sealed record ModelLabEnvironmentView(bool Ready, string? Problem, ModelLabRuntimeView? Runtime = null);

/// <summary>The listed bases and the environment check, as the API answers them.</summary>
internal sealed record ModelLabTrainingBasesView(IReadOnlyList<ModelLabTrainingBaseView> Bases, ModelLabEnvironmentView Environment);

/// <summary>The environment check with the WSL home folder and the probed environment, kept inside the service.</summary>
internal sealed record ModelLabWslEnvironment(bool Ready, string? Problem, string? Home, ModelLabRuntimeStatus? Runtime = null);

/// <summary>The file the training jobs are kept in.</summary>
internal sealed class ModelLabTrainingFile
{
    /// <summary>Every training job the lab keeps, in any order.</summary>
    public List<ModelLabTrainingJob> Jobs { get; set; } = [];
}
