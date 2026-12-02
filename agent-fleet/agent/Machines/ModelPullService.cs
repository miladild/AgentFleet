using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// Downloads models onto fleet machines through Ollama's own API (POST /api/pull), in the background,
/// so the web UI can offer a Download button with a progress bar instead of "open a terminal and run
/// ollama pull". A download keeps going if the browser is closed; the UI polls <see cref="List"/>.
/// </summary>
internal sealed partial class ModelPullService
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger _logger;
    private readonly JobRegistry<Job> _jobs = new();

    public ModelPullService(IHttpClientFactory httpClientFactory, ILogger<ModelPullService> logger)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    /// <summary>Raised when a download finishes, successfully or not, so cached health can be refreshed.</summary>
    public event Action<ModelPullStatus>? Finished;

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._/:-]{0,199}$")]
    private static partial Regex ModelNamePattern();

    public static bool IsValidModelName(string? model) => model is not null && ModelNamePattern().IsMatch(model.Trim());

    /// <summary>Starts downloading, or returns the download of the same model to the same machine already under way.</summary>
    public ModelPullStatus Start(Uri root, string model)
    {
        model = model.Trim();
        if (!IsValidModelName(model))
        {
            throw new ArgumentException($"'{model}' is not a model name Ollama accepts, for example qwen2.5-coder:7b.", nameof(model));
        }

        _jobs.Prune(DateTimeOffset.UtcNow);
        string id = IdOf(root, model);
        Job job = _jobs.Upsert(id, existing => existing is { State: JobState.Running } ? existing : Job.Begin(id, root, model));

        if (job.TryClaimStart())
        {
            _ = Task.Run(() => RunAsync(job));
        }

        return job.Snapshot();
    }

    public IReadOnlyList<ModelPullStatus> List()
    {
        _jobs.Prune(DateTimeOffset.UtcNow);
        return _jobs.All().Select(job => job.Snapshot()).OrderBy(status => status.StartedAtUtc).ToList();
    }

    public bool Cancel(string id)
    {
        if (_jobs.Get(id) is { State: JobState.Running } job)
        {
            job.RequestCancel();
            return true;
        }

        return false;
    }

    private static string IdOf(Uri root, string model) =>
        Sha256Hex.Lower($"{root.AbsoluteUri}|{model.ToLowerInvariant()}")[..16];
}
