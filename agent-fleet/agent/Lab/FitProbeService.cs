using System.Text.Json;

namespace AgentFleet;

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
    private readonly Dictionary<string, Job> _jobs = new(StringComparer.Ordinal);
    private readonly HashSet<string> _activeAddresses = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _historyGate = new();

    public FitProbeService(
        FleetOptions options,
        FleetPlanStore plans,
        FleetConfigStore config,
        IHttpClientFactory clients,
        IConfiguration configuration,
        ILogger<FitProbeService> logger,
        MeasuringMachines measuringMachines,
        TimeSpan? sizeCap = null,
        TimeSpan? jobCap = null)
    {
        _options = options;
        _plans = plans;
        _config = config;
        _clients = clients;
        _logger = logger;
        _measuringMachines = measuringMachines;
        _sizeCap = sizeCap ?? TimeSpan.FromMinutes(5);
        _jobCap = jobCap ?? TimeSpan.FromMinutes(20);
        string plansDirectory = Path.GetFullPath(configuration["FLEET_PLANS_DIR"] ?? Path.Combine(AppContext.BaseDirectory, "plans"));
        string defaultLabDirectory = Path.Combine(Path.GetDirectoryName(plansDirectory) ?? AppContext.BaseDirectory, "lab");
        string labDirectory = Path.GetFullPath(configuration["FLEET_LAB_DIR"] ?? defaultLabDirectory);
        Directory.CreateDirectory(labDirectory);
        _labDirectory = labDirectory;
        _historyPath = Path.Combine(labDirectory, "fit-history.jsonl");
        LoadInterruptedJobs();
    }

    public event Action<FitProbeJobSnapshot>? Finished;

    internal string LabDirectory => _labDirectory;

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

            Job job = new(Guid.NewGuid().ToString("N"), node.Name, node.Model, root, address, force, Thresholds());
            WriteJobMarker(job);
            _jobs.Add(job.Id, job);
            _activeAddresses.Add(address);
            PruneJobs();
            _ = Task.Run(() => RunAsync(job));
            return new FitProbeStartResult(job.Snapshot(), null);
        }
    }

    // Why a machine cannot be measured right now, or null when nothing refuses it.
    private FitProbeStartResult? RefusalBeforeStart(FleetNodeDefinition node, bool confirmHub)
    {
        if (string.Equals(node.Api, "openai", StringComparison.OrdinalIgnoreCase))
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

        if (_plans.List().Any(plan => plan.Status is PlanStatus.Running or PlanStatus.Approved))
        {
            return Refused("A plan is running or approved. Wait until it has finished before measuring.");
        }

        return null;
    }

    public IReadOnlyList<FitProbeJobSnapshot> List()
    {
        lock (_gate)
        {
            PruneJobs();
            return _jobs.Values
                .Select(job => job.Snapshot())
                .OrderByDescending(job => job.StartedAtUtc)
                .Take(20)
                .ToArray();
        }
    }

    public bool Cancel(string id)
    {
        lock (_gate)
        {
            return _jobs.TryGetValue(id, out Job? job) && job.RequestCancel("Stopped by request.");
        }
    }

    public int CancelAll(string reason)
    {
        lock (_gate)
        {
            int cancelled = 0;
            foreach (Job job in _jobs.Values)
            {
                if (job.RequestCancel(reason)) cancelled++;
            }

            return cancelled;
        }
    }

    // Why the newest stored result no longer describes the machine, or null when it still does. Asks the machine only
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

    public async Task<FitProbeLatestResult?> LatestAsync(string? requestedNode, CancellationToken cancellationToken)
    {
        string name = requestedNode?.Trim() ?? string.Empty;
        if (!_options.TryGetNode(name, out FleetNodeDefinition? node)) return null;

        // Reading the model's identity from a turned-off machine would contact it, so there is nothing to report for it.
        if (node.IsTurnedOff) return null;

        FitProbeHistoryEntry[] history = ReadHistory()
            .Where(entry => string.Equals(entry.Node, node.Name, StringComparison.Ordinal))
            .ToArray();
        FitProbeHistoryEntry? newest = history.OrderByDescending(entry => entry.WhenUtc).FirstOrDefault();
        if (newest is null) return null;

        FitProbeHistoryEntry[] run = history
            .Where(entry => entry.JobId == newest.JobId)
            .OrderBy(entry => entry.Context)
            .ToArray();
        string? staleReason = await StaleReasonAsync(node, newest, cancellationToken);
        FitPoint[] points = run.Select(ToPoint).ToArray();
        FitThresholds thresholds = Thresholds();
        return new FitProbeLatestResult(
            node.Name,
            newest.Model,
            run.Select(entry => ToResult(entry)).ToArray(),
            FitProbe.Recommend(points, thresholds),
            newest.WhenUtc,
            staleReason is not null,
            staleReason,
            thresholds.FullFitShare);
    }

    private void PruneJobs()
    {
        foreach (Job old in _jobs.Values
                     .Where(job => job.State != "running" && job.FinishedAtUtc < DateTimeOffset.UtcNow - TimeSpan.FromMinutes(15))
                     .ToArray())
        {
            _jobs.Remove(old.Id);
        }
    }
}
