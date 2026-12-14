using System.Net.Http.Headers;

namespace AgentFleet;

/// <summary>
/// The outside calls the update service makes: the version probe, the host's own actions, the remote shell, the plan check,
/// and the other long jobs that load models (a model lab job or a fit measurement), named so they can start a sentence.
/// </summary>
internal sealed record OllamaUpdateSeams(
    IOllamaVersionProbe Probe,
    IOllamaHostActions Host,
    IRemoteShellFactory Remote,
    Func<bool> PlanRunning,
    Func<string?>? OtherLongJob = null);

/// <summary>How the update service paces itself and tells its own machine apart. Production uses the defaults.</summary>
internal sealed record OllamaUpdateTuning(
    OllamaUpdateTimings? Timings = null,
    Func<Uri, bool>? IsThisMachine = null,
    TimeProvider? Clock = null);

/// <summary>
/// Updates Ollama on fleet machines when the owner clicks Update in the web UI, one machine at a time, in the background.
/// Nothing here runs by itself: no timer, no start-up call. GitHub is asked only by <see cref="CheckLatestAsync"/> (the
/// Check for updates button), and a download or an install starts only from <see cref="StartAsync"/>. What is downloaded
/// is decided on this machine from the release data (a plain version number and a fixed list of file names), never
/// from the request, and nothing runs before the file's SHA-256 matches the release's.
/// </summary>
internal sealed partial class OllamaUpdateService
{
    /// <summary>The name of the HTTP client used for the GitHub release check.</summary>
    public const string ReleaseClientName = "ollama-release-check";

    /// <summary>The name of the HTTP client used to download release files.</summary>
    public const string DownloadClientName = "ollama-update-download";

    private const int MaxReleaseBytes = 2 * 1024 * 1024;
    private const long MaxDownloadBytes = 8L * 1024 * 1024 * 1024;
    private static readonly TimeSpan ReleaseTimeout = TimeSpan.FromSeconds(15);

    private readonly IHttpClientFactory _clients;
    private readonly Func<FleetConfig> _config;
    private readonly IOllamaVersionProbe _probe;
    private readonly IOllamaHostActions _host;
    private readonly IRemoteShellFactory _remote;
    private readonly Func<bool> _planRunning;
    private readonly Func<string?> _otherLongJob;
    private readonly Func<Uri, bool> _isThisMachine;
    private readonly ILogger _logger;
    private readonly OllamaUpdateTimings _timings;
    private readonly TimeProvider _clock;

    private readonly object _gate = new();
    private readonly JobRegistry<Job> _jobs = new();
    private OllamaRelease? _release;
    private DateTimeOffset _checkedAtUtc;
    private bool _updating;

    /// <summary>Creates the service with its HTTP clients, the configuration reader, the seams it calls out through, and its logger.</summary>
    public OllamaUpdateService(
        IHttpClientFactory clients,
        Func<FleetConfig> config,
        OllamaUpdateSeams seams,
        ILogger logger,
        OllamaUpdateTuning? tuning = null)
    {
        _clients = clients;
        _config = config;
        _probe = seams.Probe;
        _host = seams.Host;
        _remote = seams.Remote;
        _planRunning = seams.PlanRunning;
        _otherLongJob = seams.OtherLongJob ?? (() => null);
        _logger = logger;
        _timings = tuning?.Timings ?? OllamaUpdateTimings.Default;
        _isThisMachine = tuning?.IsThisMachine ?? OllamaAddress.IsThisMachine;
        _clock = tuning?.Clock ?? TimeProvider.System;
    }

    /// <summary>Raised when an update finishes, successfully or not, so cached health can be refreshed.</summary>
    public event Action<OllamaUpdateStatus>? Finished;

    // ---- Reading ---------------------------------------------------------------------------------------------

    /// <summary>Every distinct Ollama address, what runs there, and what the web UI may do about it.</summary>
    public async Task<OllamaVersionsReport> ListAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<Endpoint> endpoints = Endpoints();
        string?[] versions = await Task.WhenAll(endpoints.Select(endpoint => _probe.GetVersionAsync(endpoint.Root, cancellationToken)));
        OllamaRelease? release = Latest(out DateTimeOffset checkedAt);
        bool planRunning = SafePlanRunning();

        List<OllamaMachineStatus> machines = [];
        for (int index = 0; index < endpoints.Count; index++)
        {
            machines.Add(Describe(endpoints[index], versions[index], release, planRunning));
        }

        return new OllamaVersionsReport(machines, release is null ? null : ToInfo(release, checkedAt), planRunning, IsUpdating);
    }

    /// <summary>The update jobs this service knows about, oldest first, after the ones that finished long ago have been dropped.</summary>
    public IReadOnlyList<OllamaUpdateStatus> List()
    {
        _jobs.Prune(_clock.GetUtcNow());
        return [.. _jobs.All().Select(job => job.Snapshot()).OrderBy(status => status.StartedAtUtc).ThenBy(status => status.Url, StringComparer.Ordinal)];
    }

    /// <summary>True from the start request until the last machine in that run is done.</summary>
    public bool IsUpdating
    {
        get
        {
            lock (_gate)
            {
                return _updating;
            }
        }
    }

    // ---- Checking for a newer release (the only call to GitHub) ----------------------------------------------

    /// <summary>Asks GitHub for the newest stable release and keeps the answer in memory. Called only by the owner's click.</summary>
    public async Task<OllamaReleaseInfo> CheckLatestAsync(CancellationToken cancellationToken)
    {
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ReleaseTimeout);
        try
        {
            OllamaRelease release = await FetchLatestReleaseAsync(timeout.Token);
            DateTimeOffset now = _clock.GetUtcNow();
            lock (_gate)
            {
                _release = release;
                _checkedAtUtc = now;
            }

            _logger.LogInformation("Checked GitHub for the newest stable Ollama release: {Version}.", release.Version);
            return ToInfo(release, now);
        }
        catch (OllamaReleaseException exception)
        {
            throw new OllamaUpdateException(exception.Message, StatusCodes.Status502BadGateway);
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or InvalidDataException)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            throw new OllamaUpdateException($"Could not reach GitHub: {exception.Message}", StatusCodes.Status502BadGateway);
        }
    }

    // The one request to GitHub's latest-release endpoint, read within the size limit and parsed.
    private async Task<OllamaRelease> FetchLatestReleaseAsync(CancellationToken cancellationToken)
    {
        HttpClient client = _clients.CreateClient(ReleaseClientName);
        using var request = new HttpRequestMessage(HttpMethod.Get, OllamaUpdateAssets.LatestReleaseUrl);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("agent-fleet", "1"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            string hint = (int)response.StatusCode is 403 or 429 ? " (GitHub may be limiting requests; try again later)" : string.Empty;
            throw new OllamaUpdateException($"GitHub answered HTTP {(int)response.StatusCode}{hint}.", StatusCodes.Status502BadGateway);
        }

        return OllamaUpdateAssets.ParseRelease(await ReadLimitedAsync(response.Content, MaxReleaseBytes, cancellationToken));
    }

    // ---- Starting updates -------------------------------------------------------------------------------------

    /// <summary>
    /// Starts updating the machine at <paramref name="url"/>, or every machine that may be updated when it is null.
    /// Refuses when nothing was checked, a plan is running, a model lab job or a fit measurement is running, another update is
    /// running, or the machine may not be updated.
    /// </summary>
    public async Task<IReadOnlyList<OllamaUpdateStatus>> StartAsync(string? url, CancellationToken cancellationToken)
    {
        OllamaRelease release = Latest(out _) ?? throw new OllamaUpdateException("Check for updates first: the newest release has not been looked up yet.");
        if (SafePlanRunning())
        {
            throw new OllamaUpdateException(PlanRunningMessage);
        }

        if (_otherLongJob() is { } other)
        {
            throw new OllamaUpdateException($"{other} is running. Wait until it has finished before updating Ollama: an update restarts it and interrupts model use.");
        }

        if (IsUpdating)
        {
            throw new OllamaUpdateException(UpdateRunningMessage);
        }

        IReadOnlyList<Endpoint> endpoints = SelectEndpoints(url);
        string?[] versions = await Task.WhenAll(endpoints.Select(endpoint => _probe.GetVersionAsync(endpoint.Root, cancellationToken)));
        List<Job> jobs = BeginJobs(endpoints, versions, url, release);
        if (jobs.Count == 0)
        {
            throw new OllamaUpdateException("No machine needs an update that can be run from here.");
        }

        ClaimUpdating();
        _jobs.Prune(_clock.GetUtcNow());
        foreach (Job job in jobs)
        {
            _jobs.Add(job.Id, job);
        }

        _ = Task.Run(() => RunQueueAsync(jobs));
        return [.. jobs.Select(job => job.Snapshot())];
    }

    /// <summary>The machines a start request names: the one at <paramref name="url"/>, or all of them when it is null.</summary>
    private IReadOnlyList<Endpoint> SelectEndpoints(string? url)
    {
        IReadOnlyList<Endpoint> endpoints = Endpoints();
        if (url is null)
        {
            return endpoints;
        }

        if (!OllamaAddress.TryGetRoot(url, out Uri wanted))
        {
            throw new OllamaUpdateException("url must be the machine's address, for example http://192.0.2.20:11434.", StatusCodes.Status400BadRequest);
        }

        endpoints = [.. endpoints.Where(endpoint => endpoint.Root.AbsoluteUri == wanted.AbsoluteUri)];
        if (endpoints.Count == 0)
        {
            throw new OllamaUpdateException("That address is not one of the fleet's machines.", StatusCodes.Status400BadRequest);
        }

        return endpoints;
    }

    /// <summary>One job per machine that can be updated from here. A machine named by its address must be updatable, or the request fails.</summary>
    private List<Job> BeginJobs(IReadOnlyList<Endpoint> endpoints, string?[] versions, string? url, OllamaRelease release)
    {
        List<Job> jobs = [];
        for (int index = 0; index < endpoints.Count; index++)
        {
            OllamaMachineStatus status = Describe(endpoints[index], versions[index], release, planRunning: false);
            if (!status.CanUpdate)
            {
                if (url is not null)
                {
                    throw new OllamaUpdateException(status.BlockedReason ?? "That machine cannot be updated from here.");
                }

                continue;
            }

            // CanUpdate is only true when the machine answered, so its version is known here.
            jobs.Add(Job.Begin(endpoints[index], new OllamaUpdateTarget(status.UpdateMethod, versions[index]!, release), _clock.GetUtcNow()));
        }

        return jobs;
    }

    private void ClaimUpdating()
    {
        lock (_gate)
        {
            // Checked again under the lock: two clicks must not start two updates.
            if (_updating)
            {
                throw new OllamaUpdateException(UpdateRunningMessage);
            }

            _updating = true;
        }
    }
}
