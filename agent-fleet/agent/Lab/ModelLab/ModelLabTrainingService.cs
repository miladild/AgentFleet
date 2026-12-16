using System.Collections.Concurrent;
using System.Text.Json;

namespace AgentFleet;

/// <summary>
/// The model lab's training jobs. A job runs an optional untrained baseline export, then a LoRA fine-tune, in WSL through
/// scripts/model-lab/train.py, and registers each GGUF in this PC's Ollama through the registrar. A job holds the lab job gate
/// for its whole run and never starts while a plan runs or is approved. Stop ends only the runner process this service started.
/// A job a restart finds still running is marked interrupted, and its runner is ended if it still belongs to train.py.
/// </summary>
internal sealed partial class ModelLabTrainingService
{
    /// <summary>The job kind the lab job gate records for a training job.</summary>
    public const string JobKind = "training";

    /// <summary>The kind of a model made from the untrained base.</summary>
    public const string BaselineKind = "baseline";

    /// <summary>The kind of a model made from the fine-tuned base.</summary>
    public const string TrainedKind = "trained";

    /// <summary>The least free space, in bytes, that each drive (the distro's and the lab folder's) must have before a job starts: 20 GB.</summary>
    public const long MinimumFreeBytes = 20L * 1024 * 1024 * 1024;

    /// <summary>How long a WSL environment check is kept before WSL is asked again.</summary>
    internal static readonly TimeSpan EnvironmentCacheTime = TimeSpan.FromSeconds(60);

    private static readonly TimeSpan DefaultPollInterval = TimeSpan.FromSeconds(2);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly TimeProvider _clock;
    private CachedEnvironment? _environment;
    private readonly ModelLabSource _source;
    private readonly LabJobGate _gate;
    private readonly ILabProcessLauncher _launcher;
    private readonly ILabWsl _wsl;
    private readonly ILabWslFiles _files;
    private readonly IModelLabRegistrar _registrar;
    private readonly IModelLabDatasets _datasets;
    private readonly ModelLabOllama _ollama;
    private readonly Uri _localOllama;
    private readonly ModelLabTrainingStore _store;
    private readonly ModelLabRuntimeProbe _runtime;
    private readonly Func<bool> _planBusy;
    private readonly string _distro;
    private readonly TimeSpan _pollInterval;
    private readonly ConcurrentDictionary<string, LiveTraining> _live = new(StringComparer.Ordinal);

    /// <summary>Creates the service. Jobs the last run left running are marked interrupted, and their runners are checked in the background.</summary>
    /// <param name="source">The saved source folder, which holds the training script.</param>
    /// <param name="gate">The lab job gate shared with the other lab jobs.</param>
    /// <param name="launcher">Starts the wsl.exe process of a runner.</param>
    /// <param name="wsl">Runs short commands inside the distro.</param>
    /// <param name="files">Reads and writes job files inside the distro.</param>
    /// <param name="registrar">Adds and removes the lab's models in this PC's Ollama.</param>
    /// <param name="datasets">Finds the dataset file behind a dataset id.</param>
    /// <param name="ollama">The Ollama calls, used to unload this PC's models before a run.</param>
    /// <param name="localOllama">The API root of this PC's Ollama.</param>
    /// <param name="store">The record of training jobs.</param>
    /// <param name="planBusy">True while a plan runs or is approved.</param>
    /// <param name="distro">The WSL distro that holds the environment.</param>
    /// <param name="pollInterval">How often status.json is read. Tests shorten it.</param>
    /// <param name="clock">The clock for job times and the environment cache. Tests replace it; the system clock by default.</param>
    public ModelLabTrainingService(
        ModelLabSource source,
        LabJobGate gate,
        ILabProcessLauncher launcher,
        ILabWsl wsl,
        ILabWslFiles files,
        IModelLabRegistrar registrar,
        IModelLabDatasets datasets,
        ModelLabOllama ollama,
        Uri localOllama,
        ModelLabTrainingStore store,
        Func<bool> planBusy,
        string distro,
        TimeSpan? pollInterval = null,
        TimeProvider? clock = null)
    {
        if (!ModelLabTrainingPaths.IsValidDistro(distro))
        {
            throw new ArgumentException("The WSL distro name is not valid.", nameof(distro));
        }

        _clock = clock ?? TimeProvider.System;
        _source = source;
        _gate = gate;
        _launcher = launcher;
        _wsl = wsl;
        _files = files;
        _registrar = registrar;
        _datasets = datasets;
        _ollama = ollama;
        _localOllama = localOllama;
        _store = store;
        _runtime = new ModelLabRuntimeProbe(wsl, files);
        _planBusy = planBusy;
        _distro = distro;
        _pollInterval = pollInterval ?? DefaultPollInterval;

        // Nothing from before this start can still be running in this process, so a record that says running is a lost one.
        var now = _clock.GetUtcNow();
        var interrupted = new List<ModelLabTrainingJob>();
        foreach (ModelLabTrainingJob stale in _store.List().Where(job => job.Status == ModelLabTrainingStatus.Running))
        {
            ModelLabTrainingJob marked = stale with
            {
                Status = ModelLabTrainingStatus.Interrupted,
                FinishedUtc = now,
                Error = "The backend restarted before this job finished.",
            };
            _store.Save(marked);
            interrupted.Add(marked);
        }

        Recovery = Task.Run(() => RecoverRunnersAsync(interrupted, CancellationToken.None));
    }

    /// <summary>Completes when the runners of the interrupted jobs have been checked and ended where they still run.</summary>
    public Task Recovery { get; }

    /// <summary>
    /// The listed bases and whether this PC can train at all. The environment check is kept for 60 seconds; refresh asks
    /// WSL again now (the page's Check again).
    /// </summary>
    public async Task<ModelLabTrainingBasesView> BasesAsync(CancellationToken ct, bool refresh = false)
    {
        ModelLabWslEnvironment environment = await CheckEnvironmentAsync(ct, refresh);
        ModelLabRuntimePins? defaults = ModelLabRuntimeManifest.ReadFolder(TrainerFolder());
        ModelLabRuntimeView? runtime = environment.Runtime is null ? null : ModelLabRuntimeView.Of(environment.Runtime, defaults);
        return new ModelLabTrainingBasesView(
            [.. ModelLabTrainingBases.All.Select(entry => new ModelLabTrainingBaseView(entry.Id, entry.StockModel, entry.Note))],
            new ModelLabEnvironmentView(environment.Ready, environment.Problem, runtime));
    }

    /// <summary>Forgets the last WSL environment check, so the next read asks WSL again. Called when the environment changes.</summary>
    internal void ForgetEnvironment() => _environment = null;

    /// <summary>Every training job, newest first.</summary>
    public IReadOnlyList<ModelLabTrainingJobView> List() => [.. _store.List().Select(View)];

    /// <summary>One training job, or a not-found failure.</summary>
    public ModelLabTrainingJobView Get(string id) => View(Find(id));

    /// <summary>
    /// Checks the request, takes the lab job gate and starts the job in the background. A bad request is refused with 400; a
    /// job that cannot start now (another lab job, a fit measurement or an Ollama update, a plan, a missing environment, a name
    /// in use) with 409.
    /// </summary>
    public async Task<ModelLabTrainingJobView> StartAsync(ModelLabTrainingRequest request, CancellationToken ct)
    {
        ValidTraining valid = Validate(request, _datasets);
        string scriptWsl = ModelLabTrainingPaths.WslPathOf(TrainerScriptPath());

        if (_store.List().Any(job => string.Equals(job.Name, valid.Name, StringComparison.Ordinal)))
        {
            throw new ModelLabException(ModelLabFailure.Conflict, $"A training job named {valid.Name} already exists. Delete it first.");
        }

        // A start always checks WSL again: a job must not start on an answer that is up to 60 seconds old.
        ModelLabWslEnvironment environment = await CheckEnvironmentAsync(ct, refresh: true);
        if (!environment.Ready || environment.Home is null)
        {
            throw new ModelLabException(ModelLabFailure.Conflict, environment.Problem ?? "The training environment is not ready.");
        }

        await RequireFreeSpaceAsync(ct);

        LabJobLease lease = _gate.TryAcquire(JobKind)
            ?? throw new ModelLabException(ModelLabFailure.Conflict, _gate.Refusal());
        try
        {
            if (_planBusy())
            {
                throw new ModelLabException(ModelLabFailure.Conflict, "A plan is running or approved. Training waits until it has ended.");
            }

            await UnloadLocalModelsAsync(ct);

            string id = Guid.NewGuid().ToString("N");
            var job = new ModelLabTrainingJob
            {
                Id = id,
                Name = valid.Name,
                BaseModel = valid.BaseModel,
                StockModel = valid.StockModel,
                DatasetId = valid.DatasetId,
                Status = ModelLabTrainingStatus.Running,
                Stage = "starting",
                TotalSteps = valid.MaxSteps,
                CreatedUtc = _clock.GetUtcNow(),
                IncludeBaseline = valid.IncludeBaseline,
                Epochs = valid.Epochs,
                MaxSteps = valid.MaxSteps,
                LearningRate = valid.LearningRate,
                MaxSeqLength = valid.MaxSeqLength,
                Distro = _distro,
                Home = environment.Home,
                JobDir = ModelLabTrainingPaths.Join(environment.Home, ModelLabTrainingPaths.HomeFolder, "jobs", id),
                DatasetWslPath = valid.DatasetWslPath,
                ScriptWslPath = scriptWsl,
                PythonWslPath = environment.Runtime?.PythonWslPath,
            };
            _store.Save(job);
            var live = new LiveTraining();
            _live[id] = live;
            _ = Task.Run(() => RunJobAsync(job, live, lease));
            return View(job);
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Asks a running job to stop. The runner gets SIGTERM through WSL, then the wsl.exe process that started it is ended.
    /// The record says stopped once the job has ended.
    /// </summary>
    public async Task<ModelLabTrainingJobView> StopAsync(string id, CancellationToken ct)
    {
        ModelLabTrainingJob job = Find(id);
        if (!_live.TryGetValue(id, out LiveTraining? live))
        {
            throw new ModelLabException(ModelLabFailure.Conflict, "That training job is not running.");
        }

        live.StopRequested = true;
        live.Cancellation.Cancel();
        string? pid = live.RunDir is null ? null : ReadRunnerPid(job.Distro, live.RunDir);
        if (pid is not null)
        {
            await TerminateAsync(job.Distro, pid, ct);
        }

        live.Process?.KillTree();
        return View(job);
    }

    /// <summary>
    /// Deletes a job: its models are removed through the registrar first, then its job files and its record. Refused while the
    /// job runs. If a model cannot be removed, the record stays so the deletion can be retried.
    /// </summary>
    public async Task DeleteAsync(string id, CancellationToken ct)
    {
        ModelLabTrainingJob job = Find(id);
        if (_live.ContainsKey(id))
        {
            throw new ModelLabException(ModelLabFailure.Conflict, "Stop the job before deleting it.");
        }

        foreach (ModelLabTrainingModel model in job.Models)
        {
            await _registrar.DeleteAsync(model.Name, ct);
        }

        try
        {
            _files.DeleteDirectory(job.Distro, job.JobDir);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new ModelLabException(ModelLabFailure.Upstream, $"The job files could not be deleted: {exception.Message}");
        }

        _store.Remove(id);
    }

    private ModelLabTrainingJob Find(string id) =>
        _store.Find(id) ?? throw new ModelLabException(ModelLabFailure.NotFound, "No training job has that id.");

    private ModelLabTrainingJobView View(ModelLabTrainingJob job)
    {
        if (_live.TryGetValue(job.Id, out LiveTraining? live))
        {
            job = job with
            {
                Stage = live.Stage, Step = live.Step, TotalSteps = live.TotalSteps, Loss = live.Loss,
                Error = live.Error ?? job.Error, Versions = live.Versions ?? job.Versions,
            };
        }

        return new ModelLabTrainingJobView(
            job.Id, job.Name, job.BaseModel, job.StockModel, job.DatasetId, job.Status, job.Stage, job.Step, job.TotalSteps,
            job.Loss, job.Error, job.CreatedUtc, job.FinishedUtc, job.Models,
            job.FailureTail, job.LogPath, ElapsedSecondsOf(job), job.Versions, job.BaselineCached);
    }

    // The time a job has run: up to now while it runs, its total once it has ended. Never negative.
    private int ElapsedSecondsOf(ModelLabTrainingJob job)
    {
        DateTimeOffset end = job.FinishedUtc ?? _clock.GetUtcNow();
        return Math.Max(0, (int)(end - job.CreatedUtc).TotalSeconds);
    }

    /// <summary>
    /// Whether training can run: WSL answers, and the environment's Python is in place. Never throws. The answer is kept for
    /// <see cref="EnvironmentCacheTime"/>; refresh asks WSL now and keeps the new answer.
    /// </summary>
    internal async Task<ModelLabWslEnvironment> CheckEnvironmentAsync(CancellationToken ct, bool refresh = false)
    {
        CachedEnvironment? cached = _environment;
        if (!refresh && cached is not null && _clock.GetUtcNow() - cached.CheckedUtc < EnvironmentCacheTime)
        {
            return cached.Environment;
        }

        ModelLabWslEnvironment environment = await ProbeEnvironmentAsync(ct);
        _environment = new CachedEnvironment(environment, _clock.GetUtcNow());
        return environment;
    }

    private async Task<ModelLabWslEnvironment> ProbeEnvironmentAsync(CancellationToken ct)
    {
        LabWslResult home;
        try
        {
            home = await _wsl.RunAsync(_distro, ["printenv", "HOME"], ct);
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return new ModelLabWslEnvironment(false, "WSL is not available on this PC.", null);
        }

        string homeDir = home.Output.Trim();
        if (home.ExitCode != 0 || !homeDir.StartsWith('/'))
        {
            return new ModelLabWslEnvironment(false, $"WSL distro {_distro} did not answer. Check that WSL is installed and the distro name is right.", null);
        }

        ModelLabRuntimeStatus runtime = await _runtime.ProbeAsync(_distro, homeDir, ct);
        return runtime.State switch
        {
            ModelLabRuntimeStates.Ready => new ModelLabWslEnvironment(true, null, homeDir, runtime),
            ModelLabRuntimeStates.Installing => new ModelLabWslEnvironment(false, "The training environment is being updated. Training can start when the update has finished.", homeDir, runtime),
            ModelLabRuntimeStates.Broken => new ModelLabWslEnvironment(false, "The training environment in WSL is broken: its Python cannot run. Run the model lab setup again.", homeDir, runtime),
            _ => new ModelLabWslEnvironment(false, "The training environment is not set up in WSL yet. Run the model lab setup first.", homeDir, runtime),
        };
    }

    // The folder the trainer scripts come from: the copy this build ships, else the saved source checkout (a dev run). Null when neither has them.
    private string? TrainerFolder() => ModelLabTrainerFiles.Resolve(AppContext.BaseDirectory, _source.Read().SourceDir);

    private string TrainerScriptPath()
    {
        string folder = TrainerFolder()
            ?? throw new ModelLabException(ModelLabFailure.Invalid, "The training script is not in this build, and the saved source folder does not hold it. Choose the Fleet source checkout.");
        return Path.Combine(folder, ModelLabTrainerFiles.TrainerFile);
    }

    // Training writes the base, the datasets and the GGUF files to the distro's drive and the lab folder's drive. A drive below the
    // least free space, or one that cannot be read, refuses the job before anything is written.
    private async Task RequireFreeSpaceAsync(CancellationToken ct)
    {
        LabDiskSpace space = await _wsl.DiskSpaceAsync(_distro, _source.LabFolder, ct);
        RequireDrive(space.DistroDriveFreeBytes, "the drive that holds the WSL distro");
        RequireDrive(space.LabDriveFreeBytes, "the drive that holds the lab folder");
    }

    /// <summary>Refuses when a drive has less than the least free space a job needs, or when its free space cannot be read.</summary>
    internal static void RequireDrive(long? freeBytes, string which)
    {
        if (freeBytes is null)
        {
            throw new ModelLabException(ModelLabFailure.Invalid, $"The free space on {which} could not be read, so training cannot start.");
        }

        if (freeBytes < MinimumFreeBytes)
        {
            throw new ModelLabException(ModelLabFailure.Invalid, $"Training needs 20 GB free, and {which} has less. Free some space, then start the job again.");
        }
    }

    // A failed list is refused: training needs the whole GPU, and the lab cannot tell what is still loaded.
    private Task UnloadLocalModelsAsync(CancellationToken ct) => _ollama.UnloadLoadedAsync(_localOllama, ct);

    private async Task TerminateAsync(string distro, string pid, CancellationToken ct)
    {
        try
        {
            await _wsl.RunAsync(distro, ["kill", "-TERM", pid], ct);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // The process is ended below either way; the status of the job says what happened.
        }
    }

    private string? ReadRunnerPid(string distro, string runDir)
    {
        try
        {
            string path = ModelLabTrainingPaths.Join(runDir, PidFile);
            return _files.FileExists(distro, path) ? ParsePid(_files.ReadAllText(distro, path)) : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>The pid in a runner.pid file, or null when the text is not a process id above 1.</summary>
    internal static string? ParsePid(string text)
    {
        string value = text.Trim();
        return value.Length > 0 && value.All(char.IsAsciiDigit) && int.TryParse(value, System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out int pid) && pid > 1
            ? value
            : null;
    }

    /// <summary>The last environment check and when it was made.</summary>
    private sealed record CachedEnvironment(ModelLabWslEnvironment Environment, DateTimeOffset CheckedUtc);

    /// <summary>The state of a running job, shared between the run loop and the endpoints.</summary>
    private sealed class LiveTraining
    {
        /// <summary>True once Stop was asked for.</summary>
        public volatile bool StopRequested;

        /// <summary>
        /// Cancelled by Stop. It reaches the steps that run with no runner process, the registration of the GGUF in Ollama.
        /// A source with no timer holds nothing that needs releasing, so it is not disposed.
        /// </summary>
        public CancellationTokenSource Cancellation { get; } = new();

        /// <summary>The runner's wsl.exe process while a run is in progress.</summary>
        public volatile ILabProcess? Process;

        /// <summary>The run folder inside WSL that holds the runner's pid and status.</summary>
        public volatile string? RunDir;

        /// <summary>The stage shown for the job.</summary>
        public volatile string Stage = "starting";

        /// <summary>The training step reached.</summary>
        public volatile int Step;

        /// <summary>The total training steps, when known.</summary>
        public volatile int TotalSteps;

        /// <summary>The failure message the runner reported, or null.</summary>
        public volatile string? Error;

        /// <summary>The GGUF file the runner exported, as a WSL path.</summary>
        public volatile string? GgufPath;

        /// <summary>The last training loss, when known.</summary>
        public double? Loss;

        /// <summary>The versions the runner reported in status.json, when it has reported them.</summary>
        public volatile ModelLabTrainingVersions? Versions;

        /// <summary>True when the run's baseline GGUF was served from the runner's cache.</summary>
        public volatile bool BaselineCached;

        /// <summary>Resets the progress for a run that is about to start in the given folder.</summary>
        public void Begin(string runDir)
        {
            RunDir = runDir;
            Stage = "starting";
            Step = 0;
            Loss = null;
            Error = null;
            GgufPath = null;
            BaselineCached = false;
        }
    }
}
