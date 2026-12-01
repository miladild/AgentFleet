using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// Downloads models onto fleet machines through Ollama's own API (POST /api/pull), in the background,
/// so the web UI can offer a Download button with a progress bar instead of "open a terminal and run
/// ollama pull". A download keeps going if the browser is closed; the UI polls <see cref="List"/>.
/// </summary>
internal sealed partial class ModelPullService
{
    public const string Running = "running";
    public const string Done = "done";
    public const string Failed = "failed";
    public const string Cancelled = "cancelled";

    private static readonly TimeSpan KeepFinished = TimeSpan.FromMinutes(15);

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger _logger;
    private readonly ConcurrentDictionary<string, Job> _jobs = new(StringComparer.Ordinal);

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

        Prune();
        string id = IdOf(root, model);
        Job job = _jobs.AddOrUpdate(
            id,
            _ => Job.Begin(id, root, model),
            (_, existing) => existing.State == Running ? existing : Job.Begin(id, root, model));

        if (job.TryClaimStart())
        {
            _ = Task.Run(() => RunAsync(job));
        }

        return job.Snapshot();
    }

    public IReadOnlyList<ModelPullStatus> List()
    {
        Prune();
        return _jobs.Values.Select(job => job.Snapshot()).OrderBy(status => status.StartedAtUtc).ToList();
    }

    public bool Cancel(string id)
    {
        if (_jobs.TryGetValue(id, out Job? job) && job.State == Running)
        {
            job.Cancellation.Cancel();
            return true;
        }

        return false;
    }

    private static string IdOf(Uri root, string model) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{root.AbsoluteUri}|{model.ToLowerInvariant()}")))[..16].ToLowerInvariant();

    private void Prune()
    {
        DateTimeOffset cutoff = DateTimeOffset.UtcNow - KeepFinished;
        foreach ((string id, Job job) in _jobs)
        {
            if (job.State != Running && job.FinishedAtUtc < cutoff)
            {
                _jobs.TryRemove(id, out _);
            }
        }
    }
}
