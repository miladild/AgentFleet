using System.Collections.Concurrent;
using System.Text.Json;

namespace AgentFleet;

/// <summary>
/// The model lab's training jobs. A job runs an optional untrained baseline export, then a LoRA fine-tune, in WSL through
/// scripts/model-lab/train.py, and registers each GGUF in this PC's Ollama through the registrar. A job holds the lab job gate
/// for its whole run and never starts while a plan runs or is approved. It also holds the graphics card: two models on one card can
/// freeze the computer, so every other engine gives its model back first and none loads one until the job has ended (see GraphicsCardGuard).
/// Stop ends only the runner process this service started. A run is ended in the same way when the card gets nearly full or the runner goes
/// quiet (see ModelLabRunnerWatch).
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

    /// <summary>The size of the learned part when a request names none.</summary>
    public const int DefaultLoraRank = 16;

    /// <summary>The examples learned from at once when a request names no number.</summary>
    public const int DefaultBatchSize = 2;

    /// <summary>The least that the longest example length can be set to, in tokens.</summary>
    public const int ShortestSequence = 256;

    /// <summary>The most that the longest example length can be set to, in tokens.</summary>
    public const int LongestSequence = 8192;

    // The sizes of the learned part a request can choose.
    private static readonly int[] LoraRanks = [8, 16, 32, 64];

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
    private readonly GraphicsCardGuard _cardGuard;
    private readonly Func<CancellationToken, Task<ModelLabHardwareView>>? _hardware;
    private readonly ModelLabTrainingStore _store;
    private readonly ModelLabRuntimeProbe _runtime;
    private readonly ModelLabRunnerEnd _runners;
    private readonly Func<bool> _planBusy;
    private readonly string _distro;
    private readonly TimeSpan _pollInterval;
    private readonly ConcurrentDictionary<string, LiveTraining> _live = new(StringComparer.Ordinal);
    // The jobs whose runner WSL says nothing about, so that the graphics card stays held for them.
    private readonly ConcurrentDictionary<string, bool> _unanswered = new(StringComparer.Ordinal);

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
    /// <param name="cardGuard">Clears this computer's graphics card for a job and keeps it free until the job has ended.</param>
    /// <param name="store">The record of training jobs.</param>
    /// <param name="planBusy">True while a plan runs or is approved.</param>
    /// <param name="distro">The WSL distro that holds the environment.</param>
    /// <param name="pollInterval">How often status.json is read. Tests shorten it.</param>
    /// <param name="clock">The clock for job times and the environment cache. Tests replace it; the system clock by default.</param>
    /// <param name="hardware">Reads what this computer has, for the page's estimates. Not set: nothing is known.</param>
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
        GraphicsCardGuard cardGuard,
        ModelLabTrainingStore store,
        Func<bool> planBusy,
        string distro,
        TimeSpan? pollInterval = null,
        TimeProvider? clock = null,
        Func<CancellationToken, Task<ModelLabHardwareView>>? hardware = null)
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
        _cardGuard = cardGuard;
        _hardware = hardware;
        _store = store;
        _runtime = new ModelLabRuntimeProbe(wsl, files);
        _planBusy = planBusy;
        _distro = distro;
        _pollInterval = pollInterval ?? DefaultPollInterval;
        _runners = new ModelLabRunnerEnd(wsl, files, _pollInterval);

        // Nothing from before this start can still be running in this process, so a record that says running is a lost one.
        var now = _clock.GetUtcNow();
        var interrupted = new List<ModelLabTrainingJob>();
        foreach (ModelLabTrainingJob stale in _store.List().Where(job => job.Status == ModelLabTrainingStatus.Running || job.RunnerMayRun))
        {
            ModelLabTrainingJob marked = stale;
            if (stale.Status == ModelLabTrainingStatus.Running)
            {
                marked = stale with
                {
                    Status = ModelLabTrainingStatus.Interrupted,
                    FinishedUtc = now,
                    Error = "The backend restarted before this job finished.",
                    RunnerMayRun = true,
                };
                _store.Save(marked);
            }

            interrupted.Add(marked);
        }

        // The runner of a lost job may still be learning, so nothing else gets the card until that has been looked at.
        CardLease? card = interrupted.Count == 0
            ? null
            : _cardGuard.BlockForLabJob(_localOllama, "the model lab is making sure that an earlier training job has ended");
        Recovery = Task.Run(async () =>
        {
            using (card)
            {
                await RecoverRunnersAsync(interrupted);
            }
        });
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
            [.. ModelLabTrainingBases.All.Select(entry => new ModelLabTrainingBaseView(entry.Id, entry.StockModel, entry.Note, ModelLabModelSizes.Find(entry.Id)))],
            new ModelLabEnvironmentView(environment.Ready, environment.ProblemWithFix, runtime),
            _hardware is null ? null : await _hardware(ct));
    }

    /// <summary>Forgets the last WSL environment check, so the next read asks WSL again. Called when the environment changes.</summary>
    internal void ForgetEnvironment() => _environment = null;

    /// <summary>Every training job, newest first.</summary>
    public IReadOnlyList<ModelLabTrainingJobView> List() => [.. _store.List().Select(View)];

    /// <summary>One training job, or a not-found failure.</summary>
    public ModelLabTrainingJobView Get(string id) => View(Find(id));

    /// <summary>
    /// Checks the request, takes the lab job gate and starts the job in the background. A bad request is refused with 400; a
    /// job that cannot start now (one of the ready checks is not in order, or an engine does not give the graphics card back)
    /// with 409.
    /// </summary>
    public async Task<ModelLabTrainingJobView> StartAsync(ModelLabTrainingRequest request, CancellationToken ct)
    {
        ValidTraining valid = Validate(request, _datasets);

        // A start always checks WSL again: a job must not start on an answer that is up to 60 seconds old.
        TrainingChecks checks = await CheckAsync(valid, refresh: true, ct);
        Require(checks);
        ModelLabWslEnvironment environment = checks.Environment;
        string scriptWsl = ModelLabTrainingPaths.WslPathOf(TrainerScriptPath());

        (LabJobLease lease, CardLease card) = await TakeGateAndCardAsync("a model is being taught on the same computer", ct);
        try
        {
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
                LoraRank = valid.LoraRank,
                BatchSize = valid.BatchSize,
                Compression = valid.Compression,
                Distro = _distro,
                Home = environment.Home!,
                JobDir = ModelLabTrainingPaths.Join(environment.Home!, ModelLabTrainingPaths.HomeFolder, "jobs", id),
                DatasetWslPath = valid.DatasetWslPath,
                ScriptWslPath = scriptWsl,
                PythonWslPath = environment.Runtime?.PythonWslPath,
                RunnerMayRun = true,
            };
            _store.Save(job);
            var live = new LiveTraining();
            _live[id] = live;
            _ = Task.Run(() => RunJobAsync(job, live, lease, card));
            return View(job);
        }
        catch
        {
            card.Dispose();
            lease.Dispose();
            throw;
        }
    }

    // The lab job gate and the graphics card, or the reason why the job cannot have them now; nothing stays held then.
    private async Task<(LabJobLease Lease, CardLease Card)> TakeGateAndCardAsync(string holder, CancellationToken ct)
    {
        LabJobLease lease = _gate.TryAcquire(JobKind)
            ?? throw new ModelLabException(ModelLabFailure.Conflict, _gate.Refusal());
        CardLease? card = null;
        try
        {
            // Asked again under the gate: from here on no plan is approved, but one may have been since the check.
            if (_planBusy())
            {
                throw new ModelLabException(ModelLabFailure.Conflict, "A plan is running or approved. Training waits until it has ended.");
            }

            card = await _cardGuard.ForLabJobAsync(_localOllama, holder, ct);
            if (!card.Verdict.Clear)
            {
                throw new ModelLabException(ModelLabFailure.Conflict, card.Verdict.Reason!);
            }

            await UnloadLocalModelsAsync(ct);
            return (lease, card);
        }
        catch
        {
            card?.Dispose();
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
        await TellRunnerToEndAsync(job, live, ct);
        return View(job);
    }

    // The runner gets SIGTERM through WSL, then the wsl.exe process that started it is ended. The run loop waits for the runner's real end.
    private async Task TellRunnerToEndAsync(ModelLabTrainingJob job, LiveTraining live, CancellationToken ct)
    {
        if (live.RunDir is { } runDir)
        {
            await _runners.TellAsync(job.Distro, runDir, ct);
        }

        live.Process?.KillTree();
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

        if (job.RunnerMayRun)
        {
            throw new ModelLabException(ModelLabFailure.Conflict, "The lab is still making sure that this job has ended. Try again in a minute.");
        }

        if (_gate.HeldBy == LabJobGate.Question)
        {
            throw new ModelLabException(ModelLabFailure.Conflict, "A question is being answered. Delete the job when the answers are there.");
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
            // Adding a kept model makes no progress of its own: the figures of its runs stay.
            job = live.AddsKeptModels
                ? job with { Status = ModelLabTrainingStatus.Running, Stage = RegisteringStage, Error = null }
                : WithProgress(job, live) with { Error = live.Error ?? job.Error };
        }

        var settings = new ModelLabTrainingSettings(
            job.Epochs, job.MaxSteps, job.LearningRate, job.MaxSeqLength, job.LoraRank, job.BatchSize, job.Compression, job.IncludeBaseline);
        return new ModelLabTrainingJobView(
            job.Id, job.Name, job.BaseModel, job.StockModel, job.DatasetId, job.Status, job.Stage, job.Step, job.TotalSteps,
            job.Loss, job.Error, job.CreatedUtc, job.FinishedUtc, job.Models,
            job.FailureTail, job.LogPath, ElapsedSecondsOf(job), job.Versions, job.BaselineCached,
            job.Run, job.LossHistory, job.RowsDropped, job.LossWarning, settings,
            job.Status == ModelLabTrainingStatus.Failed ? ModelLabSuggestion.For(job.Error, settings, job.Run?.Kind) : null,
            [.. job.NotAdded.Select(file => ModelNameOf(job.Name, file.Kind))],
            _unanswered.ContainsKey(job.Id) ? ModelLabRunnerEnd.NoAnswer : null);
    }

    // The job with what its runner has reported so far.
    private static ModelLabTrainingJob WithProgress(ModelLabTrainingJob job, LiveTraining live) => job with
    {
        Stage = live.Stage,
        Step = live.Step,
        TotalSteps = live.TotalSteps,
        Loss = live.Loss,
        Run = live.Run ?? job.Run,
        LossHistory = live.LossHistory,
        RowsDropped = live.RowsDropped,
        LossWarning = live.LossWarning,
        Versions = live.Versions ?? job.Versions,
    };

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
            return new ModelLabWslEnvironment(false, "WSL is not available on this PC.", null, null);
        }

        string homeDir = home.Output.Trim();
        if (home.ExitCode != 0 || !homeDir.StartsWith('/'))
        {
            return new ModelLabWslEnvironment(false, $"WSL distro {_distro} did not answer.", "Check that WSL is installed and the distro name is right.", null);
        }

        ModelLabRuntimeStatus runtime = await _runtime.ProbeAsync(_distro, homeDir, ct);
        return runtime.State switch
        {
            ModelLabRuntimeStates.Ready => new ModelLabWslEnvironment(true, null, null, homeDir, runtime),
            ModelLabRuntimeStates.Installing => new ModelLabWslEnvironment(false, "The training environment is being updated.", "Training can start when the update has finished.", homeDir, runtime),
            ModelLabRuntimeStates.Broken => new ModelLabWslEnvironment(false, "The training environment in WSL is broken: its Python cannot run.", "Run the model lab setup again.", homeDir, runtime),
            _ => new ModelLabWslEnvironment(false, "The training environment is not set up in WSL yet.", "Run the model lab setup first.", homeDir, runtime),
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

    /// <summary>Refuses when a drive has less than the least free space a job needs, or when its free space cannot be read.</summary>
    internal static void RequireDrive(long? freeBytes, string which)
    {
        if (ModelLabTrainingSpace.ProblemOf(freeBytes, which, ModelLabTrainingSpace.MinimumBytes) is { } problem)
        {
            throw new ModelLabException(ModelLabFailure.Invalid, $"{problem.Text} {problem.Fix}");
        }
    }

    // A failed list is refused: training needs the whole GPU, and the lab cannot tell what is still loaded.
    private async Task UnloadLocalModelsAsync(CancellationToken ct)
    {
        try
        {
            await _ollama.UnloadLoadedAsync(_localOllama, ct);
        }
        catch (ModelLabException exception) when (exception.InnerException is HttpRequestException cause && EngineUnloadRequest.IsRefusedConnection(cause))
        {
            // An Ollama that is off has nothing loaded.
        }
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

        /// <summary>True while kept models of an ended job are added to Ollama: there is no run and no runner then.</summary>
        public bool AddsKeptModels { get; init; }

        /// <summary>The runner's wsl.exe process while a run is in progress.</summary>
        public volatile ILabProcess? Process;

        /// <summary>The run folder inside WSL that holds the runner's pid and status.</summary>
        public volatile string? RunDir;

        /// <summary>The runner's status file as it was last read.</summary>
        public volatile string? StatusText;

        /// <summary>The stage shown for the job.</summary>
        public volatile string Stage = "starting";

        /// <summary>The run that is active, or was the last one.</summary>
        public volatile ModelLabRunPosition? Run;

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

        /// <summary>The loss at each reported step, when the runner has reported any.</summary>
        public volatile IReadOnlyList<ModelLabLossPoint>? LossHistory;

        /// <summary>The examples left out of the training, when the runner has said.</summary>
        public int? RowsDropped;

        /// <summary>Why the model learns from the full text, when it does.</summary>
        public volatile string? LossWarning;

        /// <summary>The versions the runner reported in status.json, when it has reported them.</summary>
        public volatile ModelLabTrainingVersions? Versions;

        /// <summary>True when the run's baseline GGUF was served from the runner's cache.</summary>
        public volatile bool BaselineCached;

        /// <summary>Resets the progress for a run that is about to start in the given folder.</summary>
        public void Begin(string runDir, ModelLabRunPosition run)
        {
            RunDir = runDir;
            Run = run;
            Stage = "starting";
            Step = 0;
            Loss = null;
            LossHistory = null;
            RowsDropped = null;
            LossWarning = null;
            Error = null;
            GgufPath = null;
            BaselineCached = false;
        }
    }
}
