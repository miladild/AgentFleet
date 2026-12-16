using System.Diagnostics;
using System.Net;
using System.Net.Http;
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
        public required ModelLabFakeOllama Ollama { get; init; }
    }

    private static FleetNodeConfig Text(string name, string url) => new(name, url, Baseline, "test machine");

    private Rig Build(FakeLabLauncher launcher, Func<bool>? planBusy = null, LabJobGate? gate = null, bool saveSource = true, TimeSpan? poll = null,
        string? configPath = null, Func<string?>? liveUrl = null)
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
            new ModelLabPlanBusy(planBusy ?? (() => false), TimeProvider.System),
            shell: "pwsh",
            pollInterval: poll ?? TimeSpan.FromMilliseconds(20),
            configPath: configPath,
            liveUrl: liveUrl);
        return new Rig { Service = service, Launcher = launcher, Gate = gateInstance, Source = source, Bench = bench, Ollama = ollama };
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
    public async Task A_lab_model_without_tool_support_is_not_compared()
    {
        new ModelLabStore(Path.Combine(_labDir, "variants.json")).Add(new ModelLabVariant(
            "1", "lab-tuned", Alpha, Baseline, "trained", [], null, DateTimeOffset.UtcNow, ToolsSupported: false));
        Rig rig = Build(new FakeLabLauncher());

        ModelLabException refused = await Assert.ThrowsAsync<ModelLabException>(
            () => rig.Service.StartAsync(Request(candidate: "lab-tuned:latest"), CancellationToken.None));

        Assert.Equal(ModelLabFailure.Invalid, refused.Failure);
        Assert.Contains("tool support", refused.Message, StringComparison.Ordinal);
        Assert.Empty(rig.Launcher.Started);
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
        // The side's script and the stop of its throwaway backend; nothing else was started.
        Assert.Single(launcher.Started, info => !info.ArgumentList.Contains("-Stop"));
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
        Assert.Equal("8010", ArgumentAfter(info, "-Port"));
        Assert.DoesNotContain("-Config", info.ArgumentList);
        Assert.DoesNotContain("-LiveUrl", info.ArgumentList);
        Assert.DoesNotContain("-WorkRoot", info.ArgumentList);
    }

    [Fact]
    public void The_script_is_given_the_backend_config_its_loopback_address_and_the_work_folder()
    {
        Rig rig = Build(new FakeLabLauncher(), configPath: Path.Combine(_labDir, "fleet.config.json"), liveUrl: () => "http://localhost:8123");
        string workRoot = Path.Combine(_labDir, "work-baseline");

        ProcessStartInfo info = rig.Service.BuildStartInfo(_source, Alpha, Baseline, ["lru-cache"], 1, Path.Combine(_labDir, "out"),
            workRoot, Path.Combine(_labDir, "fleet.config.json"), "http://localhost:8123", 8011);

        Assert.Equal(Path.Combine(_labDir, "fleet.config.json"), ArgumentAfter(info, "-Config"));
        Assert.Equal("http://localhost:8123", ArgumentAfter(info, "-LiveUrl"));
        Assert.Equal(workRoot, ArgumentAfter(info, "-WorkRoot"));
        Assert.Equal("8011", ArgumentAfter(info, "-Port"));
    }

    [Fact]
    public async Task A_running_side_is_given_the_backend_config_address_port_and_its_own_work_folder()
    {
        var launcher = new FakeLabLauncher { OnStart = (info, process) => { WriteResults(info, Row("lru-cache", pass: true), Row("merge-intervals", pass: true)); process.Finish(0); } };
        Rig rig = Build(launcher, configPath: Path.Combine(_labDir, "fleet.config.json"), liveUrl: () => "http://localhost:8123");

        ModelLabComparison started = await rig.Service.StartAsync(Request(), CancellationToken.None);
        await WaitFor(rig.Service, started.Id, comparison => comparison.Status == ModelLabComparisonStatus.Done);

        ProcessStartInfo baseline = launcher.Started[0];
        Assert.Equal(Path.Combine(_labDir, "fleet.config.json"), ArgumentAfter(baseline, "-Config"));
        Assert.Equal("http://localhost:8123", ArgumentAfter(baseline, "-LiveUrl"));
        Assert.Equal("8010", ArgumentAfter(baseline, "-Port"));
        Assert.Equal(Path.Combine(_labDir, "model-lab-runs", started.Id, "work-baseline"), ArgumentAfter(baseline, "-WorkRoot"));
        Assert.Equal(Path.Combine(_labDir, "model-lab-runs", started.Id, "work-candidate"), ArgumentAfter(launcher.Started[1], "-WorkRoot"));
    }

    [Theory]
    [InlineData("http://+:8000", "http://localhost:8000")]
    [InlineData("http://0.0.0.0:8001", "http://localhost:8001")]
    [InlineData("http://[::]:8002", "http://localhost:8002")]
    [InlineData("http://127.0.0.1:8003", "http://localhost:8003")]
    [InlineData("http://192.0.2.10:8004", null)]
    [InlineData("https://localhost:8443", null)]
    public void The_backend_address_is_given_in_loopback_form(string address, string? expected)
    {
        Assert.Equal(expected, ModelLabComparisonService.LoopbackUrl([address]));
    }

    [Fact]
    public void The_first_loopback_address_that_fits_is_used()
    {
        Assert.Equal("http://localhost:8001", ModelLabComparisonService.LoopbackUrl(["http://192.0.2.10:8000", "http://127.0.0.1:8001"]));
        Assert.Null(ModelLabComparisonService.LoopbackUrl([]));
    }

    [Fact]
    public async Task Stop_also_stops_the_backend_the_script_left_running_and_deletes_its_config_copies()
    {
        var launcher = new FakeLabLauncher();
        Rig rig = Build(launcher);
        ModelLabComparison started = await rig.Service.StartAsync(Request(), CancellationToken.None);
        await WaitFor(rig.Service, started.Id, comparison => launcher.Processes.Count == 1);
        string workRoot = Path.Combine(_labDir, "model-lab-runs", started.Id, "work-baseline");
        Directory.CreateDirectory(workRoot);
        File.WriteAllText(Path.Combine(workRoot, "fleet.config.json"), "{}");
        File.WriteAllText(Path.Combine(workRoot, "candidate-fleet.config.json"), "{}");

        rig.Service.Stop(started.Id);
        await WaitFor(rig.Service, started.Id, comparison => comparison.Status == ModelLabComparisonStatus.Cancelled);

        ProcessStartInfo stop = Assert.Single(launcher.Started, info => info.ArgumentList.Contains("-Stop"));
        Assert.Equal(workRoot, ArgumentAfter(stop, "-WorkRoot"));
        Assert.Equal("8010", ArgumentAfter(stop, "-Port"));
        Assert.Contains("Start-BenchBackend.ps1", string.Join(' ', stop.ArgumentList), StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(workRoot, "fleet.config.json")));
        Assert.False(File.Exists(Path.Combine(workRoot, "candidate-fleet.config.json")));
    }

    [Fact]
    public async Task A_failed_backend_stop_is_named_in_the_record()
    {
        var launcher = new FakeLabLauncher { StopExitCode = 1 };
        Rig rig = Build(launcher);
        ModelLabComparison started = await rig.Service.StartAsync(Request(), CancellationToken.None);
        await WaitFor(rig.Service, started.Id, comparison => launcher.Processes.Count == 1);

        rig.Service.Stop(started.Id);
        ModelLabComparison ended = await WaitFor(rig.Service, started.Id, comparison => comparison.Status != ModelLabComparisonStatus.Running);

        Assert.Equal(ModelLabComparisonStatus.Failed, ended.Status);
        Assert.Contains("could not be stopped", ended.Error, StringComparison.Ordinal);
        Assert.Contains("-Port 8010", ended.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_plan_that_starts_while_a_side_runs_ends_the_side_with_a_plain_reason()
    {
        var launcher = new FakeLabLauncher();
        bool busy = false;
        var gate = new LabJobGate();
        Rig rig = Build(launcher, planBusy: () => busy, gate: gate);
        ModelLabComparison started = await rig.Service.StartAsync(Request(), CancellationToken.None);
        await WaitFor(rig.Service, started.Id, comparison => launcher.Processes.Count == 1);

        busy = true;
        ModelLabComparison ended = await WaitFor(rig.Service, started.Id, comparison => comparison.Status != ModelLabComparisonStatus.Running);

        Assert.Equal(ModelLabComparisonStatus.Failed, ended.Status);
        Assert.Contains("plan", ended.Error, StringComparison.Ordinal);
        Assert.True(launcher.Processes[0].Killed);
        Assert.DoesNotContain(launcher.Started, info => info.ArgumentList.Contains("-Model") && ArgumentAfter(info, "-Model") == Candidate);
        Assert.Null(ended.CandidateResult);
        Assert.Null(gate.HeldBy);
    }

    [Fact]
    public async Task A_restart_stops_the_backend_a_comparison_left_running()
    {
        string workRoot = Path.Combine(_labDir, "model-lab-runs", "def456", "work-candidate");
        Directory.CreateDirectory(workRoot);
        File.WriteAllText(Path.Combine(workRoot, "backend.pid"), "4242");
        var store = new ModelLabComparisonStore(Path.Combine(_labDir, "model-lab-comparisons.json"));
        store.Save(new ModelLabComparison("def456", Alpha, Baseline, Candidate, ["lru-cache"], 1, ModelLabComparisonStatus.Running,
            DateTimeOffset.UtcNow.AddMinutes(-5), null, null, "candidate", 1, 1, null, null, []));
        var launcher = new FakeLabLauncher();

        Rig rig = Build(launcher);
        await rig.Service.Recovery;

        ProcessStartInfo stop = Assert.Single(launcher.Started);
        Assert.Contains("-Stop", stop.ArgumentList);
        Assert.Equal(workRoot, ArgumentAfter(stop, "-WorkRoot"));
        Assert.Equal(ModelLabComparisonStatus.Interrupted, rig.Service.Get("def456").Status);
    }

    [Fact]
    public async Task Rows_run_under_a_borrowed_machine_name_are_stored_with_the_side_model()
    {
        // A machine without a workspace of its own runs its steps under the name of the machine that lends one. The run
        // record the benchmark writes names both, each with the model of the side.
        var launcher = new FakeLabLauncher
        {
            OnStart = (info, process) =>
            {
                if (info.ArgumentList.Contains("-Stop")) return;
                string outDir = ArgumentAfter(info, "-OutDir");
                string model = ArgumentAfter(info, "-Model");
                WriteResults(info,
                    $$"""{"task":"lru-cache","run":1,"planId":"{{Guid.NewGuid():N}}","status":"done","hiddenPass":true,"minutes":2,"rounds":1,"models":"lender"}""",
                    $$"""{"task":"merge-intervals","run":1,"planId":"{{Guid.NewGuid():N}}","status":"done","hiddenPass":false,"minutes":2,"rounds":1,"models":"alpha,lender"}""");
                string run = $$"""{"startedAtUtc":"2026-12-01T10:00:00Z","nodes":[{"name":"alpha","model":"{{model}}"},{"name":"lender","model":"{{model}}"}]}""";
                // Written with a byte-order mark, as Windows PowerShell writes it.
                File.WriteAllText(Path.Combine(outDir, "run.json"), run, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
                process.Finish(0);
            },
        };
        Rig rig = Build(launcher);

        ModelLabComparison started = await rig.Service.StartAsync(Request(), CancellationToken.None);
        ModelLabComparison done = await WaitFor(rig.Service, started.Id, comparison => comparison.Status == ModelLabComparisonStatus.Done);

        IReadOnlyList<BenchModelGroup> groups = rig.Bench.Models(null, DateTimeOffset.UtcNow).Groups;
        Assert.Equal(4, groups.Sum(group => group.Runs));
        Assert.All(groups, group => Assert.Contains(group.Model, new[] { Baseline, Candidate }));
        Assert.Equal(2, groups.Where(group => group.Model == Baseline).Sum(group => group.Runs));
        Assert.Equal(2, groups.Where(group => group.Model == Candidate).Sum(group => group.Runs));
        Assert.Equal(2, done.BaselineResult!.Imported);
    }

    [Fact]
    public async Task A_side_without_a_readable_run_record_is_still_imported_under_its_own_machine()
    {
        var launcher = new FakeLabLauncher
        {
            OnStart = (info, process) =>
            {
                if (info.ArgumentList.Contains("-Stop")) return;
                WriteResults(info, Row("lru-cache", pass: true), Row("merge-intervals", pass: true));
                File.WriteAllText(Path.Combine(ArgumentAfter(info, "-OutDir"), "run.json"), "{ half written");
                process.Finish(0);
            },
        };
        Rig rig = Build(launcher);

        ModelLabComparison started = await rig.Service.StartAsync(Request(), CancellationToken.None);
        ModelLabComparison done = await WaitFor(rig.Service, started.Id, comparison => comparison.Status != ModelLabComparisonStatus.Running);

        Assert.Equal(ModelLabComparisonStatus.Done, done.Status);
        IReadOnlyList<BenchModelGroup> groups = rig.Bench.Models(null, DateTimeOffset.UtcNow).Groups;
        Assert.Equal(4, groups.Sum(group => group.Runs));
        Assert.All(groups, group => Assert.Contains(group.Model, new[] { Baseline, Candidate }));
    }

    [Fact]
    public async Task An_unreadable_settings_file_during_restart_recovery_does_not_block_later_comparisons()
    {
        string workRoot = Path.Combine(_labDir, "model-lab-runs", "fed789", "work-baseline");
        Directory.CreateDirectory(workRoot);
        File.WriteAllText(Path.Combine(workRoot, "backend.pid"), "4242");
        new ModelLabComparisonStore(Path.Combine(_labDir, "model-lab-comparisons.json")).Save(new ModelLabComparison(
            "fed789", Alpha, Baseline, Candidate, ["lru-cache"], 1, ModelLabComparisonStatus.Running,
            DateTimeOffset.UtcNow.AddMinutes(-5), null, null, "baseline", 0, 1, null, null, []));
        File.WriteAllText(Path.Combine(_labDir, "model-lab-settings.json"), "{ \"sourceDir\": ");
        var launcher = new FakeLabLauncher();

        Rig rig = Build(launcher, saveSource: false);
        await rig.Service.Recovery;

        // Once the folder is saved again, a comparison starts without a restart.
        rig.Source.Save(_source);
        ModelLabComparison started = await rig.Service.StartAsync(Request(), CancellationToken.None);
        Assert.Equal(ModelLabComparisonStatus.Running, started.Status);
        rig.Service.Stop(started.Id);
        await WaitFor(rig.Service, started.Id, comparison => comparison.Status != ModelLabComparisonStatus.Running);
    }

    [Fact]
    public async Task A_stop_that_cannot_be_launched_during_restart_recovery_does_not_block_later_comparisons()
    {
        foreach (string side in new[] { "work-baseline", "work-candidate" })
        {
            string workRoot = Path.Combine(_labDir, "model-lab-runs", "fed790", side);
            Directory.CreateDirectory(workRoot);
            File.WriteAllText(Path.Combine(workRoot, "backend.pid"), "4242");
        }

        new ModelLabComparisonStore(Path.Combine(_labDir, "model-lab-comparisons.json")).Save(new ModelLabComparison(
            "fed790", Alpha, Baseline, Candidate, ["lru-cache"], 1, ModelLabComparisonStatus.Running,
            DateTimeOffset.UtcNow.AddMinutes(-5), null, null, "candidate", 0, 1, null, null, []));
        var launcher = new FakeLabLauncher
        {
            OnStart = (info, _) =>
            {
                if (info.ArgumentList.Contains("-Stop")) throw new NotSupportedException("The shell cannot be started.");
            },
        };

        Rig rig = Build(launcher);
        await rig.Service.Recovery;

        // Both sides were tried: the first failure did not end the recovery.
        Assert.Equal(2, launcher.Started.Count(info => info.ArgumentList.Contains("-Stop")));
        ModelLabComparison started = await rig.Service.StartAsync(Request(), CancellationToken.None);
        Assert.Equal(ModelLabComparisonStatus.Running, started.Status);
        rig.Service.Stop(started.Id);
        await WaitFor(rig.Service, started.Id, comparison => comparison.Status != ModelLabComparisonStatus.Running);
    }

    [Fact]
    public async Task Rows_without_a_plan_id_are_counted_as_not_imported()
    {
        var launcher = new FakeLabLauncher
        {
            OnStart = (info, process) =>
            {
                WriteResults(info, Row("lru-cache", pass: true), """{"task":"lru-cache","run":2,"status":"done","hiddenPass":true,"minutes":1,"rounds":1}""");
                process.Finish(0);
            },
        };
        Rig rig = Build(launcher);
        ModelLabComparison started = await rig.Service.StartAsync(Request(tasks: ["lru-cache"]), CancellationToken.None);

        ModelLabComparison done = await WaitFor(rig.Service, started.Id, comparison => comparison.Status == ModelLabComparisonStatus.Done);

        Assert.Equal(2, done.BaselineResult!.Totals.Runs);
        Assert.Equal(1, done.BaselineResult.Totals.NotImported);
        Assert.Equal(1, done.BaselineResult.Imported);
        Assert.Equal(1, done.CandidateResult!.Totals.NotImported);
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

    [Fact]
    public async Task Each_side_unloads_the_loaded_models_and_warms_up_its_model_before_its_script_starts()
    {
        Rig? rig = null;
        var generatesAtStart = new List<int>();
        var launcher = new FakeLabLauncher
        {
            OnStart = (info, process) =>
            {
                if (info.ArgumentList.Contains("-Stop")) return;
                generatesAtStart.Add(rig!.Ollama.CallsTo(HttpMethod.Post, "/api/generate").Count);
                WriteResults(info, Row("lru-cache", pass: true), Row("merge-intervals", pass: true));
                process.Finish(0);
            },
        };
        rig = Build(launcher);
        rig.Ollama.Replies["GET /api/ps"] = (HttpStatusCode.OK, """{"models":[{"name":"old-model:latest"}]}""");

        ModelLabComparison started = await rig.Service.StartAsync(Request(), CancellationToken.None);
        ModelLabComparison done = await WaitFor(rig.Service, started.Id, comparison => comparison.Status == ModelLabComparisonStatus.Done);

        // Per side: one unload of the loaded model, then one warm-up of the model under test. Both come before the side's script.
        Assert.Equal(new[] { 2, 4 }, generatesAtStart);
        List<ModelLabFakeOllama.Call> generates = rig.Ollama.CallsTo(HttpMethod.Post, "/api/generate");
        List<ModelLabFakeOllama.Call> unloads = generates.Where(call => call.Body.Contains("\"keep_alive\":0", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, unloads.Count);
        Assert.All(unloads, call => Assert.Contains("old-model:latest", call.Body, StringComparison.Ordinal));
        List<ModelLabFakeOllama.Call> warmUps = generates.Where(call => !call.Body.Contains("keep_alive", StringComparison.Ordinal)).ToList();
        Assert.Contains(Baseline, warmUps[0].Body, StringComparison.Ordinal);
        Assert.Contains(Candidate, warmUps[1].Body, StringComparison.Ordinal);
        // The warm-up time is recorded per side and is not in the task minutes (two rows of 2.5 minutes each).
        Assert.True(done.BaselineResult!.WarmupSeconds >= 0);
        Assert.True(done.CandidateResult!.WarmupSeconds >= 0);
        Assert.Equal(5.0, done.BaselineResult.Totals.Minutes);
    }

    [Fact]
    public async Task A_running_side_reports_its_elapsed_time_current_task_and_last_ten_output_lines()
    {
        var launcher = new FakeLabLauncher
        {
            OnStart = (info, process) =>
            {
                if (info.ArgumentList.Contains("-Stop")) return;
                for (int line = 1; line <= 12; line++) process.Output.Add($"line {line}");
                WriteResults(info, Row("lru-cache", pass: true));
            },
        };
        Rig rig = Build(launcher);
        ModelLabComparison started = await rig.Service.StartAsync(Request(), CancellationToken.None);

        ModelLabComparison running = await WaitFor(rig.Service, started.Id, comparison => comparison.CompletedRuns == 1);

        Assert.Equal("baseline", running.Side);
        Assert.Equal("merge-intervals", running.CurrentTask);
        Assert.True(running.ElapsedSeconds >= 0);
        Assert.Equal(Enumerable.Range(3, 10).Select(line => $"line {line}").ToArray(), running.OutputTail.ToArray());
        rig.Service.Stop(started.Id);
        await WaitFor(rig.Service, started.Id, comparison => comparison.Status != ModelLabComparisonStatus.Running);
    }

    [Fact]
    public async Task The_second_side_reuses_the_backend_the_first_side_published()
    {
        var launcher = new FakeLabLauncher
        {
            OnStart = (info, process) =>
            {
                if (info.ArgumentList.Contains("-Stop")) return;
                WriteResults(info, Row("lru-cache", pass: true), Row("merge-intervals", pass: true));
                process.Finish(0);
            },
        };
        Rig rig = Build(launcher);
        ModelLabComparison started = await rig.Service.StartAsync(Request(), CancellationToken.None);
        await WaitFor(rig.Service, started.Id, comparison => comparison.Status == ModelLabComparisonStatus.Done);

        string publish = Path.Combine(_labDir, "model-lab-runs", started.Id, "work-baseline", "bin");
        Assert.DoesNotContain("-BinDir", launcher.Started[0].ArgumentList);
        Assert.Equal(publish, ArgumentAfter(launcher.Started[1], "-BinDir"));
    }

    [Fact]
    public async Task A_stop_of_the_second_side_names_the_shared_publish_so_its_backend_is_recognised()
    {
        var launcher = new FakeLabLauncher
        {
            OnStart = (info, process) =>
            {
                if (info.ArgumentList.Contains("-Stop") || ArgumentAfter(info, "-Model") != Baseline) return;
                WriteResults(info, Row("lru-cache", pass: true), Row("merge-intervals", pass: true));
                process.Finish(0);
            },
        };
        Rig rig = Build(launcher);
        ModelLabComparison started = await rig.Service.StartAsync(Request(), CancellationToken.None);
        await WaitFor(rig.Service, started.Id, _ => launcher.Processes.Count == 2);

        rig.Service.Stop(started.Id);
        await WaitFor(rig.Service, started.Id, comparison => comparison.Status == ModelLabComparisonStatus.Cancelled);

        string publish = Path.Combine(_labDir, "model-lab-runs", started.Id, "work-baseline", "bin");
        ProcessStartInfo stop = Assert.Single(launcher.Started, info => info.ArgumentList.Contains("-Stop"));
        Assert.Equal(publish, ArgumentAfter(stop, "-BinDir"));
    }

    [Fact]
    public void The_start_and_stop_info_pass_a_shared_publish_only_when_one_is_given()
    {
        Rig rig = Build(new FakeLabLauncher());
        string outDir = Path.Combine(_labDir, "out");
        string workRoot = Path.Combine(_labDir, "work-candidate");
        string publish = Path.Combine(_labDir, "work-baseline", "bin");

        ProcessStartInfo plain = rig.Service.BuildStartInfo(_source, Alpha, Baseline, ["lru-cache"], 1, outDir);
        ProcessStartInfo shared = rig.Service.BuildStartInfo(_source, Alpha, Candidate, ["lru-cache"], 1, outDir, workRoot, binDir: publish);
        ProcessStartInfo plainStop = rig.Service.BuildStopStartInfo(_source, workRoot);
        ProcessStartInfo sharedStop = rig.Service.BuildStopStartInfo(_source, workRoot, publish);

        Assert.DoesNotContain("-BinDir", plain.ArgumentList);
        Assert.Equal(publish, ArgumentAfter(shared, "-BinDir"));
        Assert.DoesNotContain("-BinDir", plainStop.ArgumentList);
        Assert.Equal(publish, ArgumentAfter(sharedStop, "-BinDir"));
    }

    [Fact]
    public void The_status_is_idle_when_no_lab_job_or_plan_runs()
    {
        Rig rig = Build(new FakeLabLauncher());

        ModelLabBusyStatus status = rig.Service.Status();

        Assert.False(status.Busy);
        Assert.Null(status.Reason);
    }

    [Fact]
    public async Task The_status_names_a_running_comparison_with_the_same_words_as_a_refused_start()
    {
        var launcher = new FakeLabLauncher();
        Rig rig = Build(launcher);
        ModelLabComparison started = await rig.Service.StartAsync(Request(), CancellationToken.None);

        ModelLabBusyStatus status = rig.Service.Status();

        Assert.True(status.Busy);
        Assert.Equal(rig.Gate.Refusal(), status.Reason);
        Assert.StartsWith("A model comparison is running", status.Reason, StringComparison.Ordinal);
        rig.Service.Stop(started.Id);
        await WaitFor(rig.Service, started.Id, comparison => comparison.Status == ModelLabComparisonStatus.Cancelled);
    }

    [Fact]
    public async Task The_status_of_a_running_plan_has_the_same_words_as_a_refused_start()
    {
        Rig rig = Build(new FakeLabLauncher(), planBusy: () => true);

        ModelLabException refused = await Assert.ThrowsAsync<ModelLabException>(() => rig.Service.StartAsync(Request(), CancellationToken.None));
        ModelLabBusyStatus status = rig.Service.Status();

        Assert.True(status.Busy);
        Assert.Equal(refused.Message, status.Reason);
    }

    [Fact]
    public async Task A_start_asks_the_plans_again_even_when_a_poll_has_kept_a_not_busy_answer()
    {
        bool busy = false;
        Rig rig = Build(new FakeLabLauncher(), planBusy: () => busy);
        Assert.False(rig.Service.Status().Busy);

        busy = true;

        await Assert.ThrowsAsync<ModelLabException>(() => rig.Service.StartAsync(Request(), CancellationToken.None));
    }

    [Fact]
    public void The_store_answers_from_memory_after_one_read_and_replaces_the_cache_on_each_write()
    {
        string path = Path.Combine(_labDir, "model-lab-comparisons.json");
        var store = new ModelLabComparisonStore(path);
        store.Save(Stored("aaa111", DateTimeOffset.UtcNow.AddMinutes(-2)));
        Assert.Single(store.List());

        // The file changes behind the store's back: the next reads still come from memory, not from the file.
        File.WriteAllText(path, "{ not json");
        Assert.Equal("aaa111", store.Find("aaa111")!.Id);

        // A write replaces the cache with what it wrote, and a new store reads the file as it stands.
        store.Save(Stored("bbb222", DateTimeOffset.UtcNow));
        Assert.Equal(new[] { "bbb222", "aaa111" }, store.List().Select(comparison => comparison.Id).ToArray());
        Assert.Equal(2, new ModelLabComparisonStore(path).List().Count);
    }

    private static ModelLabComparison Stored(string id, DateTimeOffset started) =>
        new(id, Alpha, Baseline, Candidate, ["lru-cache"], 1, ModelLabComparisonStatus.Done, started, started, null, null, 1, 1, null, null, []);
}
