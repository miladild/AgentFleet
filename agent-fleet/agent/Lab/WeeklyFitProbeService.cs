using System.Text.Json;

namespace AgentFleet;

/// <summary>
/// Measures the worker machines' context fit once a week, inside the window the config sets, and says so when a machine's
/// fit got worse since its previous measurement. Each measurement goes through FitProbeService, one at a time. The hub is
/// never measured here, no new measurement starts once the window has closed, and none starts while a plan, a model lab
/// job or an Ollama update runs (the next wake-up tries again).
/// </summary>
internal sealed partial class WeeklyFitProbeService : BackgroundService
{
    /// <summary>How often the weekly check wakes up to look for a machine to measure.</summary>
    internal static readonly TimeSpan Interval = TimeSpan.FromMinutes(10);

    /// <summary>A machine whose newest measurement is this recent is left alone, so each window measures each machine about once.</summary>
    internal static readonly TimeSpan MaximumAge = TimeSpan.FromDays(6);

    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(5);
    private const string StateFileName = "weekly-fit-state.json";
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };

    private readonly FitProbeService _fitProbes;
    private readonly FleetConfigStore _config;
    private readonly FleetOptions _options;
    private readonly FleetPlanStore _plans;
    private readonly IHttpClientFactory _clients;
    private readonly TimeProvider _time;
    private readonly IWeeklyFitNoticeSender? _sender;
    private readonly ILogger _logger;
    private readonly string _statePath;
    private readonly object _gate = new();
    private readonly HashSet<string> _weeklyJobs = new(StringComparer.Ordinal);
    private readonly WeeklyFitState _state;

    /// <summary>Creates the weekly service, which starts measurements through the fit probes and listens for their results.</summary>
    public WeeklyFitProbeService(
        FitProbeService fitProbes,
        FitProbeDependencies dependencies,
        TimeProvider time,
        IWeeklyFitNoticeSender? sender,
        ILogger logger)
    {
        _fitProbes = fitProbes;
        _config = dependencies.Config;
        _options = dependencies.Options;
        _plans = dependencies.Plans;
        _clients = dependencies.Clients;
        _time = time;
        _sender = sender;
        _logger = logger;
        _statePath = Path.Combine(fitProbes.LabDirectory, StateFileName);
        _state = LoadState();
        _fitProbes.Finished += OnFitFinished;
    }

    /// <summary>The background loop: checks for work on each wake-up until the host stops.</summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, _time);
        do
        {
            try
            {
                await TickAsync(stoppingToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _logger.LogWarning(exception, "The weekly fit measurement check failed; it will try again at the next wake-up.");
            }
        }
        while (!stoppingToken.IsCancellationRequested && await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>One wake-up: starts the next machine's measurement when the window is open and nothing else is measuring.</summary>
    internal async Task TickAsync(CancellationToken cancellationToken)
    {
        FleetWeeklyProbeConfig settings = Settings();
        if (!settings.Enabled || !WeeklyFitWindow.IsOpen(LocalNow(), settings))
        {
            return;
        }

        if (IsPlanOrMeasurementBusy())
        {
            return;
        }

        foreach (FleetNodeDefinition node in Candidates(_time.GetUtcNow()))
        {
            cancellationToken.ThrowIfCancellationRequested();

            // A machine with a model in memory may be in use, or may not answer. Either way it is tried again at the next wake-up.
            if (await LoadedAsync(node, cancellationToken) is not false)
            {
                continue;
            }

            // Checking a machine can take seconds, so the window may have closed while it was checked.
            if (!WeeklyFitWindow.IsOpen(LocalNow(), settings))
            {
                return;
            }

            if (TryStartMeasurement(node))
            {
                return;
            }
        }
    }

    // FitProbeService refuses a measurement during a plan, a model lab job or an Ollama update as well. Checking here first
    // means no machine is contacted meanwhile.
    private bool IsPlanOrMeasurementBusy() =>
        _plans.AnyActive() ||
        _fitProbes.List().Any(job => job.State == JobState.Running.ToWire()) ||
        _fitProbes.OtherLongJob() is not null;

    // Returns false when the machine's measurement waits, so the next machine is tried.
    private bool TryStartMeasurement(FleetNodeDefinition node)
    {
        lock (_gate)
        {
            FitProbeStartResult result = _fitProbes.Start(node.Name, force: true);
            if (result.Job is null)
            {
                _logger.LogDebug("The weekly fit measurement of {Node} waits: {Reason}", node.Name, result.Reason);
                return false;
            }

            _weeklyJobs.Add(result.Job.Id);
            _logger.LogInformation("The weekly fit measurement of {Node} started.", node.Name);
            return true;
        }
    }

    /// <summary>What the status endpoint shows.</summary>
    public WeeklyFitStatus Status()
    {
        FleetWeeklyProbeConfig settings = Settings();
        DateTime local = LocalNow();
        DateTimeOffset? lastRunUtc;
        lock (_gate)
        {
            lastRunUtc = _state.LastRunUtc;
        }

        WeeklyFitNodeStatus[] nodes = [.. _options.Nodes
            .Where(IsWorker)
            .Select(node => new WeeklyFitNodeStatus(node.Name, node.Model, LastMeasuredUtc(node), RegressionFor(node)))];
        return new WeeklyFitStatus(
            settings.Enabled,
            settings.DayOfWeek,
            settings.StartHour,
            settings.Hours,
            settings.Enabled ? UtcOf(WeeklyFitWindow.NextOpening(local, settings)) : null,
            lastRunUtc,
            nodes);
    }

    /// <summary>The Setup line for the weekly measurement. Null while it is off, and then the line is not shown.</summary>
    public SetupCheck? Check()
    {
        WeeklyFitStatus status = Status();
        return status.Enabled ? WeeklyFitCheck.Build(status.Nodes, status.LastRunUtc) : null;
    }

    private FleetWeeklyProbeConfig Settings() => _config.Current.WeeklyProbeSettings.Normalized();

    private DateTime LocalNow() => _time.GetLocalNow().DateTime;

    // On the night the clocks go back, a local time in the repeated hour means its first occurrence, the summer-time one.
    private DateTimeOffset UtcOf(DateTime local)
    {
        TimeZoneInfo zone = _time.LocalTimeZone;
        TimeSpan offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset).ToUniversalTime();
    }
}
