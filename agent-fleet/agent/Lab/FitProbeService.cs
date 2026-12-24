using System.Text.Json;

namespace AgentFleet;

/// <summary>Runs context-fit measurements on one machine at a time and keeps their results in the lab's history file.</summary>
internal sealed partial class FitProbeService
{
    private static readonly int[] CandidateContexts = [12288, 16384, 24576, 32768];
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private static readonly TimeSpan MetadataTimeout = TimeSpan.FromSeconds(5);

    private readonly FleetOptions _options;
    private readonly FleetPlanStore _plans;
    private readonly FleetConfigStore _config;
    private readonly IHttpClientFactory _clients;
    private readonly ILogger _logger;
    private readonly MeasuringMachines _measuringMachines;
    private readonly string _labDirectory;
    private readonly string _historyPath;
    private readonly TimeSpan _sizeCap;
    private readonly TimeSpan _jobCap;
    private readonly object _gate = new();
    private readonly JobRegistry<Job> _jobs = new();
    private readonly HashSet<string> _activeAddresses = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _historyGate = new();
    private readonly LabJobGate? _longJobs;

    /// <summary>Sets up the lab folder and marks measurements that a restart interrupted as incomplete.</summary>
    public FitProbeService(
        FitProbeDependencies dependencies,
        IConfiguration configuration,
        ILogger<FitProbeService> logger,
        MeasuringMachines measuringMachines,
        FitProbeLimits? limits = null)
    {
        _options = dependencies.Options;
        _plans = dependencies.Plans;
        _config = dependencies.Config;
        _clients = dependencies.Clients;
        _logger = logger;
        _measuringMachines = measuringMachines;
        _sizeCap = limits?.SizeCap ?? TimeSpan.FromMinutes(5);
        _jobCap = limits?.JobCap ?? TimeSpan.FromMinutes(20);
        string plansDirectory = Path.GetFullPath(configuration["FLEET_PLANS_DIR"] ?? Path.Combine(AppContext.BaseDirectory, "plans"));
        string defaultLabDirectory = Path.Combine(Path.GetDirectoryName(plansDirectory) ?? AppContext.BaseDirectory, "lab");
        string labDirectory = Path.GetFullPath(configuration["FLEET_LAB_DIR"] ?? defaultLabDirectory);
        Directory.CreateDirectory(labDirectory);
        _labDirectory = labDirectory;
        _historyPath = Path.Combine(labDirectory, "fit-history.jsonl");
        LoadInterruptedJobs();
        _longJobs = dependencies.LongJobs;
        _longJobs?.Watch(LabJobGate.FitMeasurement, () => IsMeasuring);
    }

    /// <summary>True while a measurement runs on any machine.</summary>
    internal bool IsMeasuring
    {
        get
        {
            lock (_gate)
            {
                return _activeAddresses.Count > 0;
            }
        }
    }

    /// <summary>
    /// A model lab job, an Ollama update or an engine install that runs now, named so it can start a sentence, or null. A
    /// measurement next to one of them would load models on a machine that is already busy and measure the wrong thing.
    /// </summary>
    internal string? OtherLongJob() => _longJobs?.Running(ModelLabComparisonService.JobKind, ModelLabTrainingService.JobKind, LabJobGate.Question, ModelLabRuntimeUpdateService.JobKind, LabJobGate.OllamaUpdate, LabJobGate.EngineInstall);

    /// <summary>Raised when a measurement job reaches its final state.</summary>
    public event Action<FitProbeJobSnapshot>? Finished;

    /// <summary>The folder that holds the measurement history and the job markers.</summary>
    internal string LabDirectory => _labDirectory;

    /// <summary>Starts a measurement on the named machine unless a refusal applies; the result carries the new job or the reason it was refused.</summary>
    public FitProbeStartResult Start(string? requestedNode, bool force = false, bool confirmHub = false)
    {
        string name = requestedNode?.Trim() ?? string.Empty;
        if (!_options.TryGetNode(name, out FleetNodeDefinition? node))
        {
            return Refused("That machine is not in the saved settings.");
        }

        if (RefusalBeforeStart(node, confirmHub) is { } refusal)
        {
            return refusal;
        }

        Uri root = node.OllamaRoot;
        string address = NormalizeAddress(root);
        lock (_gate)
        {
            if (_activeAddresses.Contains(address))
            {
                return Refused("A measurement is already running on this machine.");
            }

            Job job = new(Guid.NewGuid().ToString("N"), new FitProbeTarget(node.Name, node.Model, root, address), force, Thresholds());
            WriteJobMarker(job);
            _jobs.Add(job.Id, job);
            _activeAddresses.Add(address);
            _jobs.Prune(DateTimeOffset.UtcNow);
            _ = Task.Run(() => RunAsync(job));
            return new FitProbeStartResult(job.Snapshot(), null);
        }
    }

    // Why a machine cannot be measured right now, or null when nothing refuses it.
    private FitProbeStartResult? RefusalBeforeStart(FleetNodeDefinition node, bool confirmHub)
    {
        if (node.SpeaksOpenAi)
        {
            return Refused("This machine uses a compatible API, so context fit cannot be measured here.");
        }

        if (node.Vision)
        {
            return Refused("This vision machine is not available for a context-fit measurement.");
        }

        if (OllamaAddress.IsThisMachine(node.OllamaRoot) && !confirmHub)
        {
            return RefusedForConfirmation("Measuring this computer needs confirmation.");
        }

        if (_plans.AnyActive())
        {
            return Refused("A plan is running or approved. Wait until it has finished before measuring.");
        }

        if (OtherLongJob() is { } other)
        {
            return Refused($"{other} is running. Wait until it has finished before measuring.");
        }

        return null;
    }

    /// <summary>The twenty most recent measurement jobs, newest first.</summary>
    public IReadOnlyList<FitProbeJobSnapshot> List()
    {
        lock (_gate)
        {
            _jobs.Prune(DateTimeOffset.UtcNow);
            return [.. _jobs.All()
                .Select(job => job.Snapshot())
                .OrderByDescending(job => job.StartedAtUtc)
                .Take(20)];
        }
    }

    /// <summary>Asks the job with the given id to stop; returns true when a stop was requested.</summary>
    public bool Cancel(string id)
    {
        lock (_gate)
        {
            return _jobs.Get(id) is { } job && job.RequestCancel("Stopped by request.");
        }
    }

    /// <summary>Asks every job to stop with the given reason; returns how many accepted the request.</summary>
    public int CancelAll(string reason)
    {
        lock (_gate)
        {
            int cancelled = 0;
            foreach (Job job in _jobs.All())
            {
                if (job.RequestCancel(reason)) cancelled++;
            }

            return cancelled;
        }
    }

    // Why the newest stored result is out of date for the machine, or null when it still matches. Asks the machine only
    // when the model name matches, since a different model is stale already.
    private async Task<string?> StaleReasonAsync(FleetNodeDefinition node, FitProbeHistoryEntry newest, CancellationToken cancellationToken)
    {
        if (!string.Equals(node.Model, newest.Model, StringComparison.Ordinal))
        {
            return "The model changed since this was measured.";
        }

        ModelIdentity identity = await ReadIdentityAsync(_clients.CreateClient(FleetHealthMonitor.HttpClientName), node.OllamaRoot, node.Model, cancellationToken);
        if (newest.Digest is not null && identity.Digest is not null && !string.Equals(newest.Digest, identity.Digest, StringComparison.Ordinal))
        {
            return "The model data changed since this was measured.";
        }

        if (newest.Version is not null && identity.Version is not null && !string.Equals(newest.Version, identity.Version, StringComparison.Ordinal))
        {
            return "The server was updated since this was measured.";
        }

        return null;
    }

    /// <summary>The newest stored measurement of the named machine, with its recommendation and whether it is stale; null when there is none or the machine is turned off.</summary>
    public async Task<FitProbeLatestResult?> LatestAsync(string? requestedNode, CancellationToken cancellationToken)
    {
        string name = requestedNode?.Trim() ?? string.Empty;
        if (!_options.TryGetNode(name, out FleetNodeDefinition? node)) return null;

        // Reading the model's identity from a turned-off machine would contact it, so there is nothing to report for it.
        if (node.IsTurnedOff) return null;

        FitProbeHistoryEntry[] history = [.. ReadHistory().Where(entry => string.Equals(entry.Node, node.Name, StringComparison.Ordinal))];
        FitProbeHistoryEntry? newest = history.OrderByDescending(entry => entry.WhenUtc).FirstOrDefault();
        if (newest is null) return null;

        FitProbeHistoryEntry[] run = [.. history
            .Where(entry => entry.JobId == newest.JobId)
            .OrderBy(entry => entry.Context)];
        string? staleReason = await StaleReasonAsync(node, newest, cancellationToken);
        FitPoint[] points = [.. run.Select(ToPoint)];
        FitThresholds thresholds = Thresholds();
        return new FitProbeLatestResult(
            node.Name,
            newest.Model,
            [.. run.Select(entry => ToResult(entry))],
            FitProbe.Recommend(points, thresholds),
            newest.WhenUtc,
            staleReason is not null,
            staleReason,
            thresholds.FullFitShare);
    }

}
