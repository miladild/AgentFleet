using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Configuration;

namespace AgentFleet.Tests;

public sealed class ModelLabComparisonTests : IDisposable
{
    private const string Alpha = "alpha";
    private const string Baseline = "qwen2.5:7b";
    private const string Candidate = "lab-tuned";
    private const string Tags = "GET /api/tags";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "model-lab-compare-" + Guid.NewGuid().ToString("N"));
    private readonly string _source;
    private readonly string _labDir;

    public ModelLabComparisonTests()
    {
        _source = Path.Combine(_folder, "source");
        _labDir = Path.Combine(_folder, "lab");
        Directory.CreateDirectory(Path.Combine(_source, "scripts"));
        File.WriteAllText(Path.Combine(_source, "scripts", "Test-CandidateModel.ps1"), "# stub, never run in tests\n");
        foreach (string task in new[] { "lru-cache", "merge-intervals", "csv-parse" })
        {
            Directory.CreateDirectory(Path.Combine(_source, "bench", "tasks", task));
            File.WriteAllText(Path.Combine(_source, "bench", "tasks", task, "task.json"), "{}");
        }

        Directory.CreateDirectory(Path.Combine(_source, "bench", "tasks", "not-a-task"));
        Directory.CreateDirectory(_labDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private sealed class Rig
    {
        public required ModelLabComparisonService Service { get; init; }
        public required FakeLabLauncher Launcher { get; init; }
        public required LabJobGate Gate { get; init; }
        public required ModelLabSource Source { get; init; }
        public required BenchResultStore Bench { get; init; }
    }

    private static FleetNodeConfig Text(string name, string url) => new(name, url, Baseline, "test machine");

    private Rig Build(FakeLabLauncher launcher, Func<bool>? planBusy = null, LabJobGate? gate = null, bool saveSource = true, TimeSpan? poll = null)
    {
        ModelLabFakeOllama ollama = new();
        ollama.Replies[Tags] = (HttpStatusCode.OK, """{"models":[{"name":"qwen2.5:7b"},{"name":"lab-tuned:latest"}]}""");
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["FLEET_CONFIG_PATH"] = Path.Combine(_folder, "fleet.config.json") })
            .Build();
        var configStore = new FleetConfigStore(configuration);
        FleetOptions options = FleetOptions.Load(configuration, configStore);
        options.ReplaceNodes(configStore.Current with { Nodes = [Text(Alpha, "http://alpha.example.test:11434/v1")] });
        var lab = new ModelLabService(options, new ModelLabStore(Path.Combine(_labDir, "variants.json")), TestHttpClientFactory.Shared(ollama));
        var source = new ModelLabSource(Path.Combine(_labDir, "model-lab-settings.json"));
        if (saveSource) source.Save(_source);
        var bench = new BenchResultStore(_labDir);
        var gateInstance = gate ?? new LabJobGate();
        var service = new ModelLabComparisonService(
            lab, source, gateInstance, launcher, bench,
            new ModelLabComparisonStore(Path.Combine(_labDir, "model-lab-comparisons.json")),
            Path.Combine(_labDir, "model-lab-runs"),
            planBusy ?? (() => false),
            shell: "pwsh",
            pollInterval: poll ?? TimeSpan.FromMilliseconds(20));
        return new Rig { Service = service, Launcher = launcher, Gate = gateInstance, Source = source, Bench = bench };
    }

    private static ModelLabComparisonRequest Request(string[]? tasks = null, int? repeat = 1, string baseline = Baseline, string candidate = Candidate) =>
        new(Alpha, baseline, candidate, tasks ?? ["lru-cache", "merge-intervals"], repeat);

    private static string Row(string task, bool pass, string status = "done", string extra = "") =>
        $$"""{"task":"{{task}}","run":1,"planId":"{{Guid.NewGuid():N}}","status":"{{status}}","hiddenPass":{{(pass ? "true" : "false")}},"minutes":2.5,"rounds":3,"models":"alpha"{{extra}}}""";

    private static void WriteResults(ProcessStartInfo info, params string[] lines)
    {
        string outDir = ArgumentAfter(info, "-OutDir");
        Directory.CreateDirectory(outDir);
        File.WriteAllText(Path.Combine(outDir, "results.jsonl"), string.Join('\n', lines) + "\n");
    }

    private static string ArgumentAfter(ProcessStartInfo info, string name) => info.ArgumentList[info.ArgumentList.IndexOf(name) + 1];

    private static async Task<ModelLabComparison> WaitFor(ModelLabComparisonService service, string id, Func<ModelLabComparison, bool> done)
    {
        DateTime limit = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            ModelLabComparison current = service.Get(id);
            if (done(current)) return current;
            if (DateTime.UtcNow > limit) throw new Xunit.Sdk.XunitException($"Timed out; status {current.Status}.");
            await Task.Delay(20);
        }
    }

    [Fact]
    public async Task Both_sides_run_in_order_import_their_rows_and_are_summarised()
    {
        var launcher = new FakeLabLauncher
        {
            OnStart = (info, process) =>
            {
                WriteResults(info,
                    Row("lru-cache", pass: true),
                    Row("lru-cache", pass: false, status: "done"),
                    Row("merge-intervals", pass: false, status: "parked", extra: ",\"parkCauses\":\"no-progress\""),
                    Row("merge-intervals", pass: false, status: "parked", extra: ",\"parkCauses\":\"no-progress\""));
                process.Finish(0);
            },
        };
        Rig rig = Build(launcher);

        ModelLabComparison started = await rig.Service.StartAsync(Request(repeat: 2), CancellationToken.None);
        ModelLabComparison done = await WaitFor(rig.Service, started.Id, comparison => comparison.Status == ModelLabComparisonStatus.Done);

        Assert.Equal(2, launcher.Started.Count);
        Assert.Equal(Baseline, ArgumentAfter(launcher.Started[0], "-Model"));
        Assert.Equal(Candidate, ArgumentAfter(launcher.Started[1], "-Model"));
        Assert.Equal(4, done.RunsPerSide);
        Assert.Equal("lru-cache,merge-intervals", ArgumentAfter(launcher.Started[0], "-Tasks"));
        Assert.Contains("-SingleNode", launcher.Started[0].ArgumentList);
        Assert.Equal("2", ArgumentAfter(launcher.Started[0], "-Repeat"));

        ModelLabSide? side = done.BaselineResult;
        Assert.NotNull(side);
        Assert.Equal(Baseline, side.Model);
        Assert.Equal(4, side.Totals.Runs);
        Assert.Equal(1, side.Totals.PassedHidden);
        ModelLabTaskResult lru = side.Tasks.Single(task => task.Task == "lru-cache");
        Assert.Equal(2, lru.Runs);
        Assert.Equal(1, lru.PassedHidden);
        Assert.Equal("done", lru.PlanStatus);
        Assert.Equal(6, lru.Attempts);
        Assert.Equal("hidden tests failed", lru.FailureClass);
        ModelLabTaskResult merge = side.Tasks.Single(task => task.Task == "merge-intervals");
        Assert.Equal("parked", merge.PlanStatus);
        Assert.Equal("no-progress", merge.FailureClass);
        Assert.Equal(2, side.Tasks.Count);

        Assert.Equal(4, done.CandidateResult!.Totals.Runs);
        int stored = rig.Bench.Models(null, DateTimeOffset.UtcNow).Groups.Sum(group => group.Runs);
        Assert.Equal(8, stored);
        Assert.Equal(done.Id, rig.Service.List()[0].Id);
        Assert.Null(rig.Gate.HeldBy);
    }

    [Fact]
    public async Task A_second_start_while_a_comparison_runs_is_refused_with_a_conflict()
    {
        var launcher = new FakeLabLauncher();
        Rig rig = Build(launcher);
        ModelLabComparison first = await rig.Service.StartAsync(Request(), CancellationToken.None);

        ModelLabException refused = await Assert.ThrowsAsync<ModelLabException>(() => rig.Service.StartAsync(Request(), CancellationToken.None));

        Assert.Equal(ModelLabFailure.Conflict, refused.Failure);
        rig.Service.Stop(first.Id);
        await WaitFor(rig.Service, first.Id, comparison => comparison.Status == ModelLabComparisonStatus.Cancelled);
    }

    [Fact]
    public async Task A_running_plan_refuses_the_start_and_leaves_the_gate_free()
    {
        var launcher = new FakeLabLauncher();
        var gate = new LabJobGate();
        Rig rig = Build(launcher, planBusy: () => true, gate: gate);

        ModelLabException refused = await Assert.ThrowsAsync<ModelLabException>(() => rig.Service.StartAsync(Request(), CancellationToken.None));

        Assert.Equal(ModelLabFailure.Conflict, refused.Failure);
        Assert.Empty(launcher.Started);
        Assert.Null(gate.HeldBy);
    }

    [Theory]
    [InlineData("unknown-task")]
    public async Task An_unknown_task_is_refused(string task)
    {
        Rig rig = Build(new FakeLabLauncher());
        ModelLabException refused = await Assert.ThrowsAsync<ModelLabException>(() =>
            rig.Service.StartAsync(Request(tasks: ["lru-cache", task]), CancellationToken.None));
        Assert.Equal(ModelLabFailure.Invalid, refused.Failure);
    }

    [Fact]
    public async Task Bad_repeat_same_models_and_models_not_installed_are_refused()
    {
        Rig rig = Build(new FakeLabLauncher());

        Assert.Equal(ModelLabFailure.Invalid, (await Assert.ThrowsAsync<ModelLabException>(() => rig.Service.StartAsync(Request(repeat: 0), CancellationToken.None))).Failure);
        Assert.Equal(ModelLabFailure.Invalid, (await Assert.ThrowsAsync<ModelLabException>(() => rig.Service.StartAsync(Request(repeat: 6), CancellationToken.None))).Failure);
        Assert.Equal(ModelLabFailure.Invalid, (await Assert.ThrowsAsync<ModelLabException>(() => rig.Service.StartAsync(Request(candidate: Baseline), CancellationToken.None))).Failure);
        ModelLabException missing = await Assert.ThrowsAsync<ModelLabException>(() => rig.Service.StartAsync(Request(candidate: "phi4:14b"), CancellationToken.None));
        Assert.Equal(ModelLabFailure.Invalid, missing.Failure);
        Assert.Contains("phi4:14b", missing.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_missing_source_folder_is_refused_with_what_to_set()
    {
        Rig rig = Build(new FakeLabLauncher(), saveSource: false);

        ModelLabException refused = await Assert.ThrowsAsync<ModelLabException>(() => rig.Service.StartAsync(Request(), CancellationToken.None));

        Assert.Equal(ModelLabFailure.Invalid, refused.Failure);
        Assert.Contains("source folder", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Progress_is_read_from_the_results_file_while_a_side_runs()
    {
        var launcher = new FakeLabLauncher { OnStart = (info, _) => WriteResults(info, Row("lru-cache", pass: true), Row("merge-intervals", pass: true)) };
        Rig rig = Build(launcher);
        ModelLabComparison started = await rig.Service.StartAsync(Request(), CancellationToken.None);

        ModelLabComparison running = await WaitFor(rig.Service, started.Id, comparison => comparison.CompletedRuns == 2);
        Assert.Equal("baseline", running.Side);
        Assert.Equal(ModelLabComparisonStatus.Running, running.Status);

        launcher.Processes[0].Finish(0);
        await WaitFor(rig.Service, started.Id, comparison => comparison.Side == "candidate");
        launcher.Processes[1].Finish(0);
        ModelLabComparison done = await WaitFor(rig.Service, started.Id, comparison => comparison.Status == ModelLabComparisonStatus.Done);
        Assert.Null(done.Side);
        Assert.Equal(2, done.BaselineResult!.Totals.Runs);
    }

    [Fact]
    public async Task A_side_that_stops_early_marks_the_comparison_failed_and_keeps_what_it_measured()
    {
        var launcher = new FakeLabLauncher
        {
            OnStart = (info, process) =>
            {
                WriteResults(info, Row("lru-cache", pass: true));
                process.Finish(1);
            },
        };
        Rig rig = Build(launcher);

        ModelLabComparison started = await rig.Service.StartAsync(Request(), CancellationToken.None);
        ModelLabComparison ended = await WaitFor(rig.Service, started.Id, comparison => comparison.Status != ModelLabComparisonStatus.Running);

        Assert.Equal(ModelLabComparisonStatus.Failed, ended.Status);
        Assert.Contains("only 1 of 2 runs", ended.Error, StringComparison.Ordinal);
        Assert.Equal(1, ended.CandidateResult!.Totals.Runs);
    }

    [Fact]
    public async Task Stop_ends_only_the_process_the_comparison_started()
    {
        var launcher = new FakeLabLauncher();
        Rig rig = Build(launcher);
        ModelLabComparison started = await rig.Service.StartAsync(Request(), CancellationToken.None);
        await WaitFor(rig.Service, started.Id, comparison => launcher.Processes.Count == 1);

        rig.Service.Stop(started.Id);
        ModelLabComparison stopped = await WaitFor(rig.Service, started.Id, comparison => comparison.Status == ModelLabComparisonStatus.Cancelled);

        Assert.True(launcher.Processes[0].Killed);
        Assert.Equal("Stopped on request.", stopped.Error);
        Assert.Single(launcher.Started);
        ModelLabException notRunning = Assert.Throws<ModelLabException>(() => rig.Service.Stop(started.Id));
        Assert.Equal(ModelLabFailure.Conflict, notRunning.Failure);
        Assert.Equal(ModelLabFailure.NotFound, Assert.Throws<ModelLabException>(() => rig.Service.Stop("missing")).Failure);
    }

    [Fact]
    public async Task A_side_that_writes_no_results_fails_with_the_last_output_lines()
    {
        var launcher = new FakeLabLauncher
        {
            OnStart = (_, process) =>
            {
                process.Output.Add("starting the candidate backend");
                process.Output.Add("error: the model is not loaded");
                process.Finish(3);
            },
        };
        Rig rig = Build(launcher);
        ModelLabComparison started = await rig.Service.StartAsync(Request(), CancellationToken.None);

        ModelLabComparison failed = await WaitFor(rig.Service, started.Id, comparison => comparison.Status == ModelLabComparisonStatus.Failed);

        Assert.Contains("exit code 3", failed.Error, StringComparison.Ordinal);
        Assert.Equal(new[] { "starting the candidate backend", "error: the model is not loaded" }, failed.OutputTail);
        Assert.Single(launcher.Started);
        Assert.Null(failed.BaselineResult);
    }

    [Fact]
    public void A_comparison_left_running_by_a_restart_becomes_interrupted()
    {
        var store = new ModelLabComparisonStore(Path.Combine(_labDir, "model-lab-comparisons.json"));
        var stale = new ModelLabComparison("abc123", Alpha, Baseline, Candidate, ["lru-cache"], 1, ModelLabComparisonStatus.Running,
            DateTimeOffset.UtcNow.AddMinutes(-5), null, null, "candidate", 1, 1, null, null, []);
        store.Save(stale);

        Rig rig = Build(new FakeLabLauncher());

        ModelLabComparison recovered = rig.Service.Get("abc123");
        Assert.Equal(ModelLabComparisonStatus.Interrupted, recovered.Status);
        Assert.NotNull(recovered.FinishedUtc);
        Assert.Null(recovered.Side);
        Assert.Null(rig.Gate.HeldBy);
    }

    [Fact]
    public void The_start_info_passes_each_argument_as_its_own_element()
    {
        Rig rig = Build(new FakeLabLauncher());
        ProcessStartInfo info = rig.Service.BuildStartInfo(_source, Alpha, Baseline, ["lru-cache", "merge-intervals"], 3, Path.Combine(_labDir, "out dir", "baseline"));

        Assert.Equal("pwsh", info.FileName);
        Assert.False(info.UseShellExecute);
        Assert.Equal(Path.Combine(_labDir, "out dir", "baseline"), ArgumentAfter(info, "-OutDir"));
        Assert.Equal("lru-cache,merge-intervals", ArgumentAfter(info, "-Tasks"));
        Assert.Equal("3", ArgumentAfter(info, "-Repeat"));
        Assert.Contains("-File", info.ArgumentList);
    }

    [Fact]
    public void The_results_summary_reads_pass_status_minutes_and_failure_classes()
    {
        string text = string.Join('\n',
            Row("lru-cache", pass: true),
            Row("lru-cache", pass: false, status: "blocked", extra: ",\"blockedReason\":\"needs a person\""),
            Row("lru-cache", pass: false, extra: ",\"timedOut\":true"),
            Row("lru-cache", pass: false, extra: ",\"error\":\"C:\\\\private\\\\path failed\""),
            "not json",
            "{\"planId\":\"x\"}");

        IReadOnlyList<ModelLabRunRow> rows = ModelLabComparisonResults.ParseRows(text);

        Assert.Equal(4, rows.Count);
        ModelLabSide side = ModelLabComparisonResults.Summarize(Baseline, ["lru-cache"], rows, new BenchImportResult(4, 0, 0, [Baseline]));
        ModelLabTaskResult task = side.Tasks.Single();
        Assert.Equal(4, task.Runs);
        Assert.Equal(1, task.PassedHidden);
        Assert.Equal("done, blocked", task.PlanStatus);
        Assert.Equal(12, task.Attempts);
        Assert.Equal(10, task.Minutes);
        Assert.Equal("needs a person, timed out, error", task.FailureClass);
        Assert.DoesNotContain("private", task.FailureClass, StringComparison.Ordinal);
    }

    [Fact]
    public void The_source_folder_is_saved_only_when_it_holds_the_script_and_lists_the_task_folders()
    {
        var source = new ModelLabSource(Path.Combine(_labDir, "settings-test.json"));

        Assert.Equal(ModelLabFailure.Invalid, Assert.Throws<ModelLabException>(() => source.Save(Path.Combine(_folder, "nope"))).Failure);
        Assert.Equal(ModelLabFailure.Invalid, Assert.Throws<ModelLabException>(() => source.Save(_folder)).Failure);
        Assert.Equal(ModelLabFailure.Invalid, Assert.Throws<ModelLabException>(() => source.Save("  ")).Failure);

        ModelLabSourceSettings saved = source.Save(_source);
        Assert.Equal(Path.GetFullPath(_source), saved.SourceDir);
        Assert.Equal(new[] { "csv-parse", "lru-cache", "merge-intervals" }, source.TaskIds());
    }
}
