using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace AgentFleet;

/// <summary>
/// The model lab's comparisons. Each one runs the candidate-model script twice on the same tasks: the baseline, then the
/// candidate, each on its own machine name with -SingleNode. Each finished side is imported into the bench result store.
/// Comparisons share the lab job gate with other lab jobs and never run while a plan runs or is approved. A stop ends only the
/// process this service started, and the throwaway backend that process left behind. A comparison a restart finds still
/// running is marked interrupted, and the backends it left behind are stopped.
/// </summary>
internal sealed partial class ModelLabComparisonService
{
    /// <summary>The most times each task may run per side.</summary>
    public const int MaximumRepeat = 5;

    /// <summary>The job kind the lab job gate records for a comparison.</summary>
    public const string JobKind = "comparison";

    /// <summary>The port the throwaway benchmark backend of a comparison runs on. The script refuses a live backend's or Ollama's port.</summary>
    public const int BenchPort = 8010;

    private const string ResultsFile = "results.jsonl";
    private const string RunRecordFile = "run.json";
    private const string BackendPidFile = "backend.pid";
    private const string ConfigCopyFile = "fleet.config.json";
    private const string CandidateConfigFile = "candidate-fleet.config.json";
    private const int TailLines = 20;
    private const int LiveTailLines = 10;
    private const int StopLimitSeconds = 60;
    private const string PlanStarted = "A plan was approved or started while this comparison ran, so the side was stopped. Run the comparison again when the fleet is idle.";
    private const string PlanBusy = "A plan is running or approved. A comparison waits until it has ended.";

    private static readonly string[] Sides = ["baseline", "candidate"];
    private static readonly TimeSpan DefaultPollInterval = TimeSpan.FromSeconds(2);

    private readonly ModelLabService _lab;
    private readonly ModelLabSource _source;
    private readonly LabJobGate _gate;
    private readonly ILabProcessLauncher _launcher;
    private readonly BenchResultStore _bench;
    private readonly ModelLabComparisonStore _store;
    private readonly string _runsRoot;
    private readonly ModelLabPlanBusy _planBusy;
    private readonly string _shell;
    private readonly TimeSpan _pollInterval;
    private readonly string? _configPath;
    private readonly Func<string?>? _liveUrl;
    private readonly ConcurrentDictionary<string, LiveComparison> _live = new(StringComparer.Ordinal);

    /// <summary>Creates the service and marks any comparison the last run left running as interrupted.</summary>
    /// <param name="lab">The model lab, for the machines and their installed models.</param>
    /// <param name="source">The saved source folder and its task list.</param>
    /// <param name="gate">The lab job gate shared with the other lab jobs.</param>
    /// <param name="launcher">Starts the script processes.</param>
    /// <param name="bench">The bench result store the finished sides are imported into.</param>
    /// <param name="store">The record of comparisons.</param>
    /// <param name="runsRoot">The folder under which each comparison keeps its results, one folder per side.</param>
    /// <param name="planBusy">Whether a plan runs or is approved: polls read it through its one-second cache, a start asks again.</param>
    /// <param name="shell">The PowerShell executable the script runs under.</param>
    /// <param name="pollInterval">How often the progress is read from the results file. Tests shorten it.</param>
    /// <param name="configPath">The backend's own fleet.config.json, passed to the script as -Config.</param>
    /// <param name="liveUrl">The loopback address of the running backend, passed to the script as -LiveUrl. Read when a side starts.</param>
    public ModelLabComparisonService(
        ModelLabService lab,
        ModelLabSource source,
        LabJobGate gate,
        ILabProcessLauncher launcher,
        BenchResultStore bench,
        ModelLabComparisonStore store,
        string runsRoot,
        ModelLabPlanBusy planBusy,
        string? shell = null,
        TimeSpan? pollInterval = null,
        string? configPath = null,
        Func<string?>? liveUrl = null)
    {
        _lab = lab;
        _source = source;
        _gate = gate;
        _launcher = launcher;
        _bench = bench;
        _store = store;
        _runsRoot = runsRoot;
        _planBusy = planBusy;
        _shell = shell ?? (OperatingSystem.IsWindows() ? "powershell.exe" : "pwsh");
        _pollInterval = pollInterval ?? DefaultPollInterval;
        _configPath = configPath;
        _liveUrl = liveUrl;

        // Nothing from before this start can still be running, so a record that says running is a lost one.
        List<ModelLabComparison> stale = [.. _store.List().Where(comparison => comparison.Status == ModelLabComparisonStatus.Running)];
        foreach (ModelLabComparison lost in stale)
        {
            _store.Save(lost with
            {
                Status = ModelLabComparisonStatus.Interrupted,
                FinishedUtc = DateTimeOffset.UtcNow,
                Error = "The backend restarted before this comparison finished.",
                Side = null,
            });
        }

        // A restart can leave a throwaway backend running. The new comparisons wait for these stops (see StartAsync).
        Recovery = Task.Run(() => StopLeftoverBackendsAsync(stale));
    }

    /// <summary>Completes when the throwaway backends a restart found still running have been stopped. Never faults.</summary>
    public Task Recovery { get; }

    /// <summary>The comparisons, newest first, with the progress of any that is running.</summary>
    public IReadOnlyList<ModelLabComparison> List() => [.. _store.List().Select(Merge)];

    /// <summary>
    /// Whether a lab job or a plan holds the machines now. The reason is the text a refused start gets, in the same order:
    /// the lab job gate first, then the plan check.
    /// </summary>
    public ModelLabBusyStatus Status()
    {
        if (_gate.Running() is not null) return new ModelLabBusyStatus(true, _gate.Refusal());
        if (_planBusy.Cached()) return new ModelLabBusyStatus(true, PlanBusy);
        return new ModelLabBusyStatus(false, null);
    }

    /// <summary>One comparison, or a not-found failure.</summary>
    public ModelLabComparison Get(string id)
    {
        ModelLabComparison comparison = _store.Find(id) ?? throw new ModelLabException(ModelLabFailure.NotFound, "No comparison has that id.");
        return Merge(comparison);
    }

    /// <summary>
    /// Checks the request, takes the lab job gate and starts the comparison in the background. Refuses with a bad-request
    /// failure for a request that cannot run, and a conflict while another lab job runs or a plan runs or is approved.
    /// </summary>
    public async Task<ModelLabComparison> StartAsync(ModelLabComparisonRequest request, CancellationToken ct)
    {
        string node = (request.Node ?? string.Empty).Trim();
        if (node.Length == 0) throw new ModelLabException(ModelLabFailure.Invalid, "node is required.");
        string baseline = ModelLabService.ValidBaseName(request.Baseline);
        string candidate = ModelLabService.ValidBaseName(request.Candidate);
        if (ModelLabService.SameName(baseline, candidate))
        {
            throw new ModelLabException(ModelLabFailure.Invalid, "baseline and candidate must be different models.");
        }

        int repeat = request.Repeat ?? 1;
        if (repeat < 1 || repeat > MaximumRepeat)
        {
            throw new ModelLabException(ModelLabFailure.Invalid, $"repeat must be from 1 to {MaximumRepeat}.");
        }

        string sourceDir = _source.RequireSourceDir();
        IReadOnlyList<string> tasks = ValidTasks(request.Tasks, _source.TaskIds(sourceDir));

        IReadOnlyList<string> installed = await _lab.ModelsAsync(node, ct);
        foreach (string model in new[] { baseline, candidate })
        {
            if (!installed.Any(name => ModelLabService.SameName(name, model)))
            {
                throw new ModelLabException(ModelLabFailure.Invalid, $"{node} has no model named {model}. Install it on that machine first.");
            }
        }

        // A backend a restart left behind must be stopped before its port is used again.
        await Recovery.WaitAsync(ct);

        // A plan run needs tool calls, so a lab model that reports none would only measure that it cannot use them.
        ModelLabVariant? untooled = _lab.Variants().FirstOrDefault(variant =>
            !variant.ToolsSupported && variant.Node == node && (Untagged(baseline) == variant.Name || Untagged(candidate) == variant.Name));
        if (untooled is not null)
        {
            throw new ModelLabException(ModelLabFailure.Invalid, $"{untooled.Name} does not report tool support, which plan runs need. It cannot be compared.");
        }

        LabJobLease lease = _gate.TryAcquire(JobKind)
            ?? throw new ModelLabException(ModelLabFailure.Conflict, _gate.Refusal());
        try
        {
            if (_planBusy.Fresh())
            {
                throw new ModelLabException(ModelLabFailure.Conflict, PlanBusy);
            }

            var comparison = new ModelLabComparison(
                Guid.NewGuid().ToString("N"), node, baseline, candidate, tasks, repeat, ModelLabComparisonStatus.Running,
                DateTimeOffset.UtcNow, null, null, null, 0, tasks.Count * repeat, null, null, []);
            _store.Save(comparison);
            var live = new LiveComparison();
            _live[comparison.Id] = live;
            _ = Task.Run(() => RunAsync(comparison, live, sourceDir, lease));
            return Merge(comparison);
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    /// <summary>Asks a running comparison to stop. Its script process and that process's tree are ended; the record says cancelled.</summary>
    public ModelLabComparison Stop(string id)
    {
        if (!_live.TryGetValue(id, out LiveComparison? live))
        {
            Get(id);
            throw new ModelLabException(ModelLabFailure.Conflict, "That comparison is not running.");
        }

        live.Cancel.Cancel();
        return Get(id);
    }

    private static IReadOnlyList<string> ValidTasks(IReadOnlyList<string>? requested, IReadOnlyList<string> known)
    {
        if (requested is null || requested.Count == 0)
        {
            throw new ModelLabException(ModelLabFailure.Invalid, "Choose at least one task.");
        }

        List<string> tasks = [];
        foreach (string raw in requested)
        {
            string task = (raw ?? string.Empty).Trim();
            if (!known.Contains(task, StringComparer.Ordinal))
            {
                throw new ModelLabException(ModelLabFailure.Invalid, $"'{task}' is not a task in the source folder.");
            }

            if (!tasks.Contains(task, StringComparer.Ordinal)) tasks.Add(task);
        }

        return tasks;
    }

    private ModelLabComparison Merge(ModelLabComparison comparison)
    {
        if (!_live.TryGetValue(comparison.Id, out LiveComparison? live)) return comparison;
        return comparison with
        {
            Side = live.Side,
            CompletedRuns = live.Completed,
            ElapsedSeconds = live.SideClock is { } clock && live.Side is not null ? (int)clock.Elapsed.TotalSeconds : 0,
            CurrentTask = live.CurrentTask,
            OutputTail = live.Process?.RecentOutput().TakeLast(LiveTailLines).ToArray() ?? [],
        };
    }

    /// <summary>Runs both sides, then saves the outcome. It never throws: a failure is recorded on the comparison.</summary>
    private async Task RunAsync(ModelLabComparison comparison, LiveComparison live, string sourceDir, LabJobLease lease)
    {
        ModelLabSide? baseline = null;
        ModelLabSide? candidate = null;
        ModelLabComparison outcome;
        try
        {
            baseline = await RunSideAsync(comparison, live, "baseline", comparison.Baseline, sourceDir);
            candidate = await RunSideAsync(comparison, live, "candidate", comparison.Candidate, sourceDir);
            // A side that stopped early still shows what it measured, but the comparison is not presented as complete.
            outcome = live.Shortfall is null
                ? comparison with { Status = ModelLabComparisonStatus.Done, BaselineResult = baseline, CandidateResult = candidate }
                : comparison with { Status = ModelLabComparisonStatus.Failed, Error = live.Shortfall, BaselineResult = baseline, CandidateResult = candidate };
        }
        catch (OperationCanceledException) when (live.Cancel.IsCancellationRequested)
        {
            outcome = live.Failure is null
                ? comparison with { Status = ModelLabComparisonStatus.Cancelled, Error = "Stopped on request.", BaselineResult = baseline, CandidateResult = candidate }
                : comparison with { Status = ModelLabComparisonStatus.Failed, Error = live.Failure, BaselineResult = baseline, CandidateResult = candidate };
        }
        catch (ModelLabJobException failure)
        {
            outcome = comparison with { Status = ModelLabComparisonStatus.Failed, Error = failure.Message, OutputTail = failure.Output, BaselineResult = baseline, CandidateResult = candidate };
        }
        catch (Exception exception)
        {
            outcome = comparison with { Status = ModelLabComparisonStatus.Failed, Error = $"The comparison could not finish. {exception.Message}", BaselineResult = baseline, CandidateResult = candidate };
        }
        finally
        {
            lease.Dispose();
        }

        _store.Save(outcome with { FinishedUtc = DateTimeOffset.UtcNow, Side = null });
        _live.TryRemove(comparison.Id, out _);
    }

    private async Task<ModelLabSide> RunSideAsync(ModelLabComparison comparison, LiveComparison live, string side, string model, string sourceDir)
    {
        string outDir = Path.Combine(_runsRoot, comparison.Id, side);
        Directory.CreateDirectory(outDir);
        string resultsPath = Path.Combine(outDir, ResultsFile);
        string workRoot = WorkRootOf(comparison.Id, side);
        // The first side publishes the backend into its own work folder; the second side reuses that publish, so both sides run one build.
        string? binDir = side == Sides[0] ? null : BinDirOf(comparison.Id);

        live.Side = side;
        live.Completed = 0;
        live.CurrentTask = null;
        live.SideClock = Stopwatch.StartNew();
        // Before the side's tasks: the machine's loaded models are unloaded and the model under test is loaded. Not task time.
        var warmup = Stopwatch.StartNew();
        await _lab.WarmUpAsync(comparison.Node, model, live.Cancel.Token);
        double warmupSeconds = Math.Round(warmup.Elapsed.TotalSeconds, 1);

        ProcessStartInfo startInfo = BuildStartInfo(sourceDir, comparison.Node, model, comparison.Tasks, comparison.Repeat, outDir,
            workRoot, _configPath, _liveUrl?.Invoke(), BenchPort, binDir);
        ILabProcess process = _launcher.Start(startInfo);
        live.Process = process;
        try
        {
            while (!process.HasExited)
            {
                StopIfPlanBusy(live);
                live.Cancel.Token.ThrowIfCancellationRequested();
                live.Completed = CountLines(resultsPath, live.Completed);
                live.CurrentTask = TaskAt(comparison, live.Completed);
                await Task.WhenAny(process.Exited, Task.Delay(_pollInterval, live.Cancel.Token));
            }

            int code = await process.Exited;
            StopIfPlanBusy(live);
            live.Cancel.Token.ThrowIfCancellationRequested();
            string text = File.Exists(resultsPath) ? await File.ReadAllTextAsync(resultsPath, live.Cancel.Token) : string.Empty;
            IReadOnlyList<ModelLabRunRow> rows = ModelLabComparisonResults.ParseRows(text);
            if (rows.Count == 0)
            {
                throw new ModelLabJobException(
                    $"The {side} run wrote no results (exit code {code.ToString(CultureInfo.InvariantCulture)}).",
                    process.RecentOutput().TakeLast(TailLines).ToArray());
            }

            live.Completed = rows.Count;
            int expected = comparison.Tasks.Count * comparison.Repeat;
            if (rows.Count < expected)
            {
                live.Shortfall = string.Create(CultureInfo.InvariantCulture, $"The {side} run finished only {rows.Count} of {expected} runs, so the two sides are not comparable.");
            }

            BenchImportResult imported = await ImportAsync(comparison, side, model, text, outDir, live.Cancel.Token);
            return ModelLabComparisonResults.Summarize(model, comparison.Tasks, rows, imported) with { WarmupSeconds = warmupSeconds };
        }
        finally
        {
            // Only the process this side started is ended, and only when the comparison was stopped while it ran. Killing the
            // script skips its own cleanup, so the throwaway backend it started is stopped here, with the same work folder.
            if (live.Cancel.IsCancellationRequested)
            {
                process.KillTree();
                if (!await TryStopBackendAsync(sourceDir, workRoot, binDir))
                {
                    live.Failure ??= $"The throwaway backend could not be stopped. Stop it with bench\\Start-BenchBackend.ps1 -Stop -Port {BenchPort}.";
                }
            }

            live.Process = null;
        }
    }

    // A plan that starts or is approved while a side runs ends the side: the fleet's machines are not to be shared with a benchmark.
    private void StopIfPlanBusy(LiveComparison live)
    {
        if (live.Cancel.IsCancellationRequested || !_planBusy.Cached()) return;
        live.Failure = PlanStarted;
        live.Cancel.Cancel();
    }

    private string WorkRootOf(string comparisonId, string side) => Path.Combine(_runsRoot, comparisonId, "work-" + side);

    // The published backend the first side made. Every later side of the comparison runs from it.
    private string BinDirOf(string comparisonId) => Path.Combine(WorkRootOf(comparisonId, Sides[0]), "bin");

    // The task the run is on, from the completed rows: each task runs its repeats in a row, so the rows so far say which one.
    private static string? TaskAt(ModelLabComparison comparison, int completed) =>
        completed < comparison.Tasks.Count * comparison.Repeat ? comparison.Tasks[completed / comparison.Repeat] : null;

    private async Task<bool> TryStopBackendAsync(string sourceDir, string workRoot, string? binDir = null)
    {
        try
        {
            return await StopBenchBackendAsync(sourceDir, workRoot, binDir, CancellationToken.None);
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    // Runs the benchmark backend script with -Stop on the comparison port and the given work folder, then deletes the
    // configuration copies the backend and the script left in that folder. True when the stop script exited cleanly.
    private async Task<bool> StopBenchBackendAsync(string sourceDir, string workRoot, string? binDir, CancellationToken ct)
    {
        ILabProcess process = _launcher.Start(BuildStopStartInfo(sourceDir, workRoot, binDir));
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(StopLimitSeconds));
        using CancellationTokenRegistration end = limit.Token.Register(process.KillTree);
        int code = await process.Exited;
        DeleteConfigCopies(workRoot);
        return code == 0;
    }

    private static void DeleteConfigCopies(string workRoot)
    {
        foreach (string name in new[] { ConfigCopyFile, CandidateConfigFile })
        {
            try
            {
                File.Delete(Path.Combine(workRoot, name));
            }
            catch (IOException)
            {
                // A copy that cannot be deleted is named in the record of the side; the backend is stopped either way.
            }
        }
    }

    // The leftovers of comparisons a restart found running: each side whose work folder holds a backend pid is stopped.
    // It never throws: every comparison start waits for it, so a failure here (an unreadable settings file, a stop that
    // cannot be launched) would otherwise refuse every later comparison until the next restart. A backend it could not
    // stop is reported by the port check of the next start instead.
    private async Task StopLeftoverBackendsAsync(IReadOnlyList<ModelLabComparison> stale)
    {
        try
        {
            string? sourceDir = SavedSourceOrNull();
            if (sourceDir is null) return;
            foreach (ModelLabComparison comparison in stale)
            {
                foreach (string side in Sides)
                {
                    string workRoot = WorkRootOf(comparison.Id, side);
                    try
                    {
                        if (!File.Exists(Path.Combine(workRoot, BackendPidFile))) continue;
                        // A candidate side ran from the shared publish, so its backend is recognised by that folder.
                        _ = await TryStopBackendAsync(sourceDir, workRoot, side == Sides[0] ? null : BinDirOf(comparison.Id));
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        // One side that cannot be stopped does not keep the others from being stopped.
                    }
                }
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // See above: nothing more can be done for these leftovers here.
        }
    }

    private string? SavedSourceOrNull()
    {
        try
        {
            return _source.Read().SourceDir;
        }
        catch (Exception exception) when (exception is ModelLabException or JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // The side's run record (run.json, written by the benchmark next to the results) names every machine of the throwaway
    // backend with its model. A side can run its steps under a second machine name: a machine without a workspace of its
    // own borrows another machine's, under that machine's name. Without the record those rows would name a machine the
    // import does not know and be stored without a model. The machine the comparison ran on stays in the map as well, for a
    // side whose record is missing or unreadable.
    private async Task<BenchImportResult> ImportAsync(ModelLabComparison comparison, string side, string model, string resultsText, string outDir, CancellationToken ct)
    {
        var envelope = new Dictionary<string, object?>
        {
            ["resultsJsonl"] = resultsText,
            ["models"] = new Dictionary<string, string> { [comparison.Node] = model },
            ["label"] = $"Comparison {comparison.Id[..8]} {side}",
        };
        string? run = await ReadRunRecordAsync(Path.Combine(outDir, RunRecordFile), ct);
        if (run is not null) envelope["run"] = run;
        using var body = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(envelope));
        return await _bench.ImportAsync(body, DateTimeOffset.UtcNow, ct);
    }

    // The run record's text when it is a JSON object, or null: a missing or broken record must not fail the import of the results.
    private static async Task<string?> ReadRunRecordAsync(string path, CancellationToken ct)
    {
        try
        {
            if (!File.Exists(path)) return null;
            string text = (await File.ReadAllTextAsync(path, ct)).TrimStart((char)0xFEFF);
            using JsonDocument document = JsonDocument.Parse(text);
            return document.RootElement.ValueKind == JsonValueKind.Object ? text : null;
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string Untagged(string model) => model.EndsWith(":latest", StringComparison.Ordinal) ? model[..^":latest".Length] : model;

    /// <summary>
    /// The start info for one side: the shell, the script and its arguments as a list. Nothing is joined into a command string.
    /// The script gets the backend's own configuration (-Config) and address (-LiveUrl), so it checks the live backend this
    /// process runs, and the throwaway backend's port and work folder, so a stop can find them afterwards.
    /// </summary>
    internal ProcessStartInfo BuildStartInfo(string sourceDir, string node, string model, IReadOnlyList<string> tasks, int repeat, string outDir,
        string? workRoot = null, string? configPath = null, string? liveUrl = null, int port = BenchPort, string? binDir = null)
    {
        var startInfo = new ProcessStartInfo(_shell) { WorkingDirectory = sourceDir };
        List<string> arguments =
        [
            "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass",
            "-File", Path.Combine(sourceDir, ModelLabSource.ScriptRelativePath.Replace('/', Path.DirectorySeparatorChar)),
            "-Node", node,
            "-Model", model,
            "-SingleNode",
            // One argument holding the comma-separated ids: -File binds a second value to nothing, and the script splits the list.
            "-Tasks", string.Join(',', tasks),
            "-Repeat", repeat.ToString(CultureInfo.InvariantCulture),
            "-OutDir", outDir,
            "-Port", port.ToString(CultureInfo.InvariantCulture),
        ];
        if (configPath is not null) arguments.AddRange(["-Config", configPath]);
        if (liveUrl is not null) arguments.AddRange(["-LiveUrl", liveUrl]);
        if (workRoot is not null) arguments.AddRange(["-WorkRoot", workRoot]);
        // Without a binDir the script publishes the backend itself; with one it reuses that publish.
        if (binDir is not null) arguments.AddRange(["-BinDir", binDir]);
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        return startInfo;
    }

    /// <summary>
    /// The start info that stops the throwaway backend of one work folder on the comparison port. A binDir names the published
    /// backend the stop must recognise when it is not the one in the work folder (see BinDirOf).
    /// </summary>
    internal ProcessStartInfo BuildStopStartInfo(string sourceDir, string workRoot, string? binDir = null)
    {
        var startInfo = new ProcessStartInfo(_shell) { WorkingDirectory = sourceDir };
        List<string> arguments =
        [
            "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass",
            "-File", Path.Combine(sourceDir, "bench", "Start-BenchBackend.ps1"),
            "-Stop",
            "-Port", BenchPort.ToString(CultureInfo.InvariantCulture),
            "-WorkRoot", workRoot,
        ];
        if (binDir is not null) arguments.AddRange(["-BinDir", binDir]);
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        return startInfo;
    }

    /// <summary>
    /// The loopback address of a backend that listens on loopback or on every interface, written as http://localhost:port.
    /// Addresses are tried in order; a wildcard listener (+, *, 0.0.0.0, [::]) counts as reachable on loopback. Null when none fits.
    /// </summary>
    internal static string? LoopbackUrl(IEnumerable<string> addresses)
    {
        foreach (string address in addresses)
        {
            string text = address.Replace("://+", "://0.0.0.0", StringComparison.Ordinal).Replace("://*", "://0.0.0.0", StringComparison.Ordinal);
            if (!Uri.TryCreate(text, UriKind.Absolute, out Uri? uri) || uri.Scheme != Uri.UriSchemeHttp) continue;
            bool reachable = uri.IsLoopback || uri.Host is "0.0.0.0" or "[::]" or "::" or "localhost";
            if (reachable) return $"http://localhost:{uri.Port.ToString(CultureInfo.InvariantCulture)}";
        }

        return null;
    }

    /// <summary>
    /// Counts the lines with text in the results file while the script is still writing it. The file is opened for shared
    /// reading, so the script's writes are not blocked; a read that fails keeps the last count rather than showing zero.
    /// </summary>
    internal static int CountLines(string path, int lastCount)
    {
        if (!File.Exists(path)) return 0;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            int count = 0;
            while (reader.ReadLine() is { } line)
            {
                if (!string.IsNullOrWhiteSpace(line)) count++;
            }

            return count;
        }
        catch (IOException)
        {
            return lastCount;
        }
    }

    /// <summary>The live state of a running comparison: its side, the runs done on it, its process and its stop token.</summary>
    private sealed class LiveComparison
    {
        public CancellationTokenSource Cancel { get; } = new();
        public volatile string? Side;
        public volatile string? Shortfall;
        /// <summary>The plain reason the comparison was ended by the lab rather than by a request, or null.</summary>
        public volatile string? Failure;
        public volatile int Completed;
        public volatile ILabProcess? Process;
        /// <summary>The task the side is on, or null while its warm-up runs or when no task is left.</summary>
        public volatile string? CurrentTask;
        /// <summary>Started when the side starts, so the elapsed time counts from the side's start.</summary>
        public volatile Stopwatch? SideClock;
    }
}
