using System.ComponentModel;
using System.Text.Json;

namespace AgentFleet;

/// <summary>
/// Updates the model lab's training environment. The new one is built in its own folder under envs (named after its unsloth
/// version) by the shipped setup.sh, tested with a small training run, and only then made the current one by moving the
/// envs/current link. The one it replaces becomes envs/previous, for a rollback; any older folder is removed. llama.cpp keeps
/// its pinned tag, and the legacy venv is never changed. An update holds the lab job gate for its whole run.
/// </summary>
internal sealed partial class ModelLabRuntimeUpdateService
{
    /// <summary>The job kind the lab job gate records for an update.</summary>
    public const string JobKind = "runtime-update";

    /// <summary>The message for a WSL that did not answer.</summary>
    private const string WslProblem = "WSL did not answer. Check that WSL is installed and the distro name is right.";

    private const string SetupScript = "setup.sh";
    private const string DatasetFile = "dataset.jsonl";
    private const string JobFile = "smoke.json";
    private const string StatusFile = "status.json";
    private const string SetupPidFile = "setup.pid";
    private const string RecordFile = ModelLabRuntimeProbe.RecordFile;

    // The shell that runs setup.sh records its own process id, then replaces itself with bash running the script. The
    // arguments are passed as positional parameters, never spliced into the command text.
    private const string SetupWrapper = "echo $$ > \"$0\"; exec bash \"$1\" \"${@:2}\"";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly ModelLabSource _source;
    private readonly LabJobGate _gate;
    private readonly ILabProcessLauncher _launcher;
    private readonly ILabWsl _wsl;
    private readonly ILabWslFiles _files;
    private readonly Func<CancellationToken, Task<CardLease>> _takeCard;
    private readonly TimeSpan _cardPatience;
    private readonly TimeSpan _pause;
    private readonly ModelLabRunnerEnd _runners;
    private readonly ModelLabRuntimeUpdateStore _store;
    private readonly PyPiReleases _releases;
    private readonly Func<bool> _planBusy;
    private readonly string _distro;
    private readonly Action _environmentChanged;
    private readonly TimeProvider _clock;
    private readonly ModelLabRuntimeProbe _probe;
    private readonly ModelLabRuntimeLinks _links;
    private readonly object _lock = new();
    private LiveUpdate? _live;
    // True while WSL does not say whether the runner of the test run has ended, so that the graphics card stays held for it.
    private volatile bool _unanswered;

    /// <summary>Creates the service. An update the last run left running is marked interrupted, and its folders are cleaned in the background.</summary>
    /// <param name="source">The saved source folder, which may hold the trainer scripts.</param>
    /// <param name="gate">The lab job gate shared with the other lab jobs.</param>
    /// <param name="launcher">Starts the wsl.exe process of the setup and of the test run.</param>
    /// <param name="wsl">Runs short commands inside the distro.</param>
    /// <param name="files">Reads and writes files inside the distro.</param>
    /// <param name="takeCard">Clears this computer's graphics card for the test run and holds it until the lease is disposed.</param>
    /// <param name="blockCard">Keeps this computer's graphics card free of other models until the lease is disposed, while the runner of an earlier update is ended.</param>
    /// <param name="store">The record of the latest update.</param>
    /// <param name="releases">Looks up the newest releases on PyPI.</param>
    /// <param name="planBusy">True while a plan runs or is approved.</param>
    /// <param name="distro">The WSL distro that holds the environment.</param>
    /// <param name="environmentChanged">Called when the environment in use changes, so the training page asks WSL again.</param>
    /// <param name="clock">The clock for the update times. Tests replace it; the system clock by default.</param>
    /// <param name="cardPatience">How long the test run waits for an engine that is at work. Ten minutes by default: the new environment took longer to build.</param>
    /// <param name="pause">The time between two looks at a runner or at the card. Tests shorten it.</param>
    public ModelLabRuntimeUpdateService(
        ModelLabSource source,
        LabJobGate gate,
        ILabProcessLauncher launcher,
        ILabWsl wsl,
        ILabWslFiles files,
        Func<CancellationToken, Task<CardLease>> takeCard,
        Func<CardLease> blockCard,
        ModelLabRuntimeUpdateStore store,
        PyPiReleases releases,
        Func<bool> planBusy,
        string distro,
        Action environmentChanged,
        TimeProvider? clock = null,
        TimeSpan? cardPatience = null,
        TimeSpan? pause = null)
    {
        if (!ModelLabTrainingPaths.IsValidDistro(distro))
        {
            throw new ArgumentException("The WSL distro name is not valid.", nameof(distro));
        }

        _source = source;
        _gate = gate;
        _launcher = launcher;
        _wsl = wsl;
        _files = files;
        _takeCard = takeCard;
        _cardPatience = cardPatience ?? TimeSpan.FromMinutes(10);
        _pause = pause ?? TimeSpan.FromSeconds(2);
        _runners = new ModelLabRunnerEnd(wsl, files, _pause);
        _store = store;
        _releases = releases;
        _planBusy = planBusy;
        _distro = distro;
        _environmentChanged = environmentChanged;
        _clock = clock ?? TimeProvider.System;
        _probe = new ModelLabRuntimeProbe(wsl, files);
        _links = new ModelLabRuntimeLinks(wsl, distro);

        // Nothing from before this start can still be running here, so a record that says running is a lost update.
        RuntimeUpdateJob? last = store.Latest;
        if (last is { Status: ModelLabTrainingStatus.Running } or { RunnerMayRun: true })
        {
            RuntimeUpdateJob interrupted = last;
            if (last.Status == ModelLabTrainingStatus.Running)
            {
                interrupted = last with
                {
                    Status = ModelLabTrainingStatus.Interrupted,
                    FinishedUtc = _clock.GetUtcNow(),
                    Error = "The backend restarted before the update finished. The training page shows the environment in use.",
                };
                store.Save(interrupted);
            }

            // The test run of a lost update may still be learning, so nothing else gets the card until that has been looked at.
            CardLease? card = interrupted.RunnerMayRun ? blockCard() : null;
            Recovery = Task.Run(async () =>
            {
                using (card)
                {
                    if (interrupted.RunnerMayRun && !ModelLabRunnerEnd.ComputerStartedAfter(interrupted.CreatedUtc, _clock.GetUtcNow()))
                    {
                        await EndRunnerAsync(interrupted, terminate: true);
                    }
                }

                await RecoverAsync(interrupted);
            });
        }
        else
        {
            Recovery = Task.CompletedTask;
        }
    }

    /// <summary>Completes when the folders of an interrupted update have been checked and cleaned.</summary>
    public Task Recovery { get; }

    /// <summary>The latest update as the API answers it, or null when none has been made.</summary>
    public RuntimeUpdateView? Latest()
    {
        RuntimeUpdateJob? job = _store.Latest;
        return job is null ? null : View(job);
    }

    /// <summary>
    /// The installed versions and the newest releases on PyPI. Asks PyPI only when called (a check the person makes), never on a poll.
    /// The installed versions are null when WSL does not answer.
    /// </summary>
    public async Task<RuntimeCheckView> CheckAsync(CancellationToken ct)
    {
        RuntimeReleases available = await _releases.LatestAsync(ct);
        ProbedRuntime? probed = await ProbeAsync(ct);
        var installed = probed is null
            ? new InstalledRuntime(null, null)
            : new InstalledRuntime(probed.Status.UnslothVersion, probed.Status.UnslothZooVersion);
        bool updateAvailable = installed.UnslothVersion != available.Unsloth || installed.UnslothZooVersion != available.UnslothZoo;
        return new RuntimeCheckView(installed, available, updateAvailable);
    }

    /// <summary>
    /// Starts an update to the given release numbers and returns it as it starts. Refused with 400 for a version that is not a
    /// release number, and with 409 for a version already in use or kept as the previous one, a plan or another lab job.
    /// </summary>
    public async Task<RuntimeUpdateView> StartAsync(RuntimeUpdateRequest request, CancellationToken ct)
    {
        RuntimeReleases target = TargetOf(request);
        string trainerFolder = TrainerFolder()
            ?? throw Invalid("The training script is not in this build, and the saved source folder does not hold it. Choose the Fleet source checkout.");
        await RecoveredAsync();

        ProbedRuntime probed = await ProbeAsync(ct) ?? throw Conflict(WslProblem);
        string envs = EnvsOf(probed.Home);
        if (target.Unsloth == ModelLabRuntimeLinks.NameOf(await _probe.ReadLinkAsync(_distro, Join(envs, ModelLabRuntimeLinks.CurrentName), ct)))
        {
            throw Conflict($"The training environment already uses unsloth {target.Unsloth}.");
        }

        if (target.Unsloth == ModelLabRuntimeLinks.NameOf(await _probe.ReadLinkAsync(_distro, Join(envs, ModelLabRuntimeLinks.PreviousName), ct)))
        {
            throw Conflict($"unsloth {target.Unsloth} is the earlier environment. Roll back to it instead.");
        }

        string llamaTag = probed.Status.LlamaCppTag ?? ModelLabRuntimeManifest.ReadFolder(trainerFolder)?.LlamaCppTag
            ?? throw Invalid("The pinned llama.cpp tag is not known. Run the model lab setup first.");
        if (!ModelLabRuntimeManifest.IsVersionName(llamaTag))
        {
            throw Invalid("The pinned llama.cpp tag has unexpected characters.");
        }

        await RequireFreeSpaceAsync(ct);

        LabJobLease lease = _gate.TryAcquire(JobKind) ?? throw Conflict(_gate.Refusal());
        try
        {
            if (_planBusy())
            {
                throw Conflict("A plan is running or approved. The update waits until it has ended.");
            }

            string id = Guid.NewGuid().ToString("N");
            var job = new RuntimeUpdateJob
            {
                Id = id,
                Status = ModelLabTrainingStatus.Running,
                Stage = ModelLabRuntimeUpdateStages.Installing,
                UnslothVersion = target.Unsloth,
                UnslothZooVersion = target.UnslothZoo,
                LlamaCppTag = llamaTag,
                CreatedUtc = _clock.GetUtcNow(),
                Distro = _distro,
                Home = probed.Home,
                JobDir = Join(LabHome(probed.Home), "jobs", "update-" + id),
            };
            _store.Save(job);
            var live = new LiveUpdate(job, trainerFolder);
            lock (_lock)
            {
                _live = live;
            }

            _ = Task.Run(() => RunAsync(live, lease));
            return View(job);
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Asks the running update to stop. The setup or the test run is ended, and the new environment is removed. Refused with 409
    /// when no update runs, or once the switch to the new environment has begun.
    /// </summary>
    public async Task<RuntimeUpdateView> StopAsync(CancellationToken ct)
    {
        LiveUpdate live = Running() ?? throw Conflict("The training environment update is not running.");
        if (live.Job.Stage == ModelLabRuntimeUpdateStages.Switching)
        {
            throw Conflict("The update is switching to the new environment and can no longer be stopped.");
        }

        live.StopRequested = true;
        string? pid = live.PidPath is null ? null : ModelLabRunnerEnd.ReadPid(_files, live.Job.Distro, live.PidPath);
        if (pid is not null)
        {
            await TerminateAsync(pid, ct);
        }

        live.Process?.KillTree();
        return View(live.Job);
    }

    /// <summary>
    /// Makes the earlier environment the current one again, and the current one the earlier. Refused with 409 when there is no
    /// earlier environment, its Python cannot run, a plan runs or is approved, or a lab job runs. Returns the version now in use.
    /// </summary>
    public async Task<string> RollbackAsync(CancellationToken ct)
    {
        await RecoveredAsync();
        ProbedRuntime probed = await ProbeAsync(ct) ?? throw Conflict(WslProblem);
        string envs = EnvsOf(probed.Home);
        string currentPath = Join(envs, ModelLabRuntimeLinks.CurrentName);
        string previousPath = Join(envs, ModelLabRuntimeLinks.PreviousName);

        string? previous = await _probe.ReadLinkAsync(_distro, previousPath, ct);
        if (previous is null)
        {
            throw Conflict("There is no earlier environment to roll back to.");
        }

        if (!await _probe.IsExecutableAsync(_distro, Join(envs, previous, "bin", "python"), ct))
        {
            throw Conflict("The earlier environment is missing or its Python cannot run, so there is nothing to roll back to.");
        }

        LabJobLease lease = _gate.TryAcquire(JobKind) ?? throw Conflict(_gate.Refusal());
        try
        {
            if (_planBusy())
            {
                throw Conflict("A plan is running or approved. Rolling back waits until it has ended.");
            }

            string? current = await _probe.ReadLinkAsync(_distro, currentPath, ct);
            // The earlier link moves first, so both links name an environment that exists at every step.
            await MoveLinkAsync(previousPath, current, ct);
            await _links.ReplaceAsync(currentPath, previous, ct);
            _environmentChanged();
            return ModelLabRuntimeLinks.NameOf(previous)!;
        }
        finally
        {
            lease.Dispose();
        }
    }

    // Cleans what an update left when the backend restarted: its job folder, and its new environment unless that is the one in use now.
    private async Task RecoverAsync(RuntimeUpdateJob job)
    {
        try
        {
            string envs = EnvsOf(job.Home);
            string? current = ModelLabRuntimeLinks.NameOf(await _probe.ReadLinkAsync(job.Distro, Join(envs, ModelLabRuntimeLinks.CurrentName), CancellationToken.None));
            string? previous = ModelLabRuntimeLinks.NameOf(await _probe.ReadLinkAsync(job.Distro, Join(envs, ModelLabRuntimeLinks.PreviousName), CancellationToken.None));
            if (job.UnslothVersion != current && job.UnslothVersion != previous)
            {
                _files.DeleteDirectory(job.Distro, Join(envs, job.UnslothVersion));
            }

            _files.DeleteDirectory(job.Distro, job.JobDir);
            _store.Save(job with { RunnerMayRun = false });
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Nothing else depends on the cleanup; a folder left here is not linked, so it is never used.
        }
    }

    private async Task<ProbedRuntime?> ProbeAsync(CancellationToken ct)
    {
        LabWslResult home;
        try
        {
            home = await _wsl.RunAsync(_distro, ["printenv", "HOME"], ct);
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            return null;
        }

        string homeDir = home.Output.Trim();
        if (home.ExitCode != 0 || !homeDir.StartsWith('/'))
        {
            return null;
        }

        return new ProbedRuntime(homeDir, await _probe.ProbeAsync(_distro, homeDir, ct));
    }

    private async Task RequireFreeSpaceAsync(CancellationToken ct)
    {
        LabDiskSpace space = await _wsl.DiskSpaceAsync(_distro, _source.LabFolder, ct);
        ModelLabTrainingService.RequireDrive(space.DistroDriveFreeBytes, "the drive that holds the WSL distro");
        ModelLabTrainingService.RequireDrive(space.LabDriveFreeBytes, "the drive that holds the lab folder");
    }

    private string? TrainerFolder() => ModelLabTrainerFiles.Resolve(AppContext.BaseDirectory, _source.Read().SourceDir);

    private LiveUpdate? Running()
    {
        lock (_lock)
        {
            return _live;
        }
    }

    private RuntimeUpdateView View(RuntimeUpdateJob job)
    {
        DateTimeOffset end = job.FinishedUtc ?? _clock.GetUtcNow();
        int elapsed = Math.Max(0, (int)(end - job.CreatedUtc).TotalSeconds);
        return new RuntimeUpdateView(
            job.Id, job.Status, job.Stage, job.UnslothVersion, job.UnslothZooVersion, job.LlamaCppTag,
            job.CreatedUtc, job.FinishedUtc, elapsed, _unanswered ? ModelLabRunnerEnd.NoAnswer : job.Error, job.FailureTail);
    }

    // Returns once the runner of the test run has ended. While WSL does not say whether it has, the update shows what to do about it.
    private async Task EndRunnerAsync(RuntimeUpdateJob job, bool terminate)
    {
        await _runners.EndAsync(job.Distro, job.JobDir, terminate, onNoAnswer: () => _unanswered = true);
        _unanswered = false;
    }

    // Waits for what is left of an interrupted update, but not for a WSL that does not answer.
    private async Task RecoveredAsync()
    {
        while (await Task.WhenAny(Recovery, Task.Delay(_pause)) != Recovery)
        {
            if (_unanswered) throw Conflict(ModelLabRunnerEnd.NoAnswer);
        }

        await Recovery;
    }

    private async Task TerminateAsync(string pid, CancellationToken ct)
    {
        try
        {
            await _wsl.RunAsync(_distro, ["kill", "-TERM", pid], ct);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // The process is ended by the caller's kill as well; the record says what happened.
        }
    }

    private async Task MoveLinkAsync(string linkPath, string? target, CancellationToken ct)
    {
        if (target is null)
        {
            await _links.RemoveAsync(linkPath, ct);
        }
        else
        {
            await _links.ReplaceAsync(linkPath, target, ct);
        }
    }

    private static RuntimeReleases TargetOf(RuntimeUpdateRequest request)
    {
        if (!ReleaseVersions.IsPlain(request.UnslothVersion) || !ReleaseVersions.IsPlain(request.UnslothZooVersion))
        {
            throw Invalid("The versions must be release numbers, such as 2026.12.9 for unsloth and for unsloth_zoo.");
        }

        return new RuntimeReleases(request.UnslothVersion!, request.UnslothZooVersion!);
    }

    private static string LabHome(string home) => Join(home, ModelLabTrainingPaths.HomeFolder);

    private static string EnvsOf(string home) => Join(LabHome(home), ModelLabRuntimeProbe.EnvsFolder);

    private static string EnvDirOf(RuntimeUpdateJob job) => Join(EnvsOf(job.Home), job.UnslothVersion);

    private static string Join(params string[] parts) => ModelLabTrainingPaths.Join(parts);

    private static ModelLabException Invalid(string message) => new(ModelLabFailure.Invalid, message);

    private static ModelLabException Conflict(string message) => new(ModelLabFailure.Conflict, message);

    /// <summary>The environment a probe found, with the home folder it was found in.</summary>
    private sealed record ProbedRuntime(string Home, ModelLabRuntimeStatus Status);

    /// <summary>The update that is running: its record as it stands, its step's process, and the pid file that names the process in WSL.</summary>
    private sealed class LiveUpdate(RuntimeUpdateJob job, string trainerFolder)
    {
        /// <summary>The trainer folder the setup script and the runner come from.</summary>
        public string TrainerFolder { get; } = trainerFolder;

        /// <summary>The record as it stands; each stage change saves it.</summary>
        public RuntimeUpdateJob Job { get; set; } = job;

        /// <summary>True once Stop was asked for.</summary>
        public volatile bool StopRequested;

        /// <summary>The wsl.exe process of the step that runs now, if any.</summary>
        public volatile ILabProcess? Process;

        /// <summary>The pid file, as a WSL path, of the step that runs now. Stop ends the process it names.</summary>
        public volatile string? PidPath;
    }
}
