using System.Diagnostics;
using System.Net;
using System.Text.Json;

namespace AgentFleet.Tests;

public sealed partial class ModelLabTrainingTests : IDisposable
{
    private const string GgufName = "model-q4_k_m.gguf";
    private const string Ps = "GET /api/ps";
    private const string Tags = "GET /api/tags";
    private const string Generate = "/api/generate";
    private const string CachedBaselineDir = "/home/tester/fleet-modellab/baselines/unsloth--Qwen3-0.6B-q4_k_m-b13258";
    private const string CachedGguf = CachedBaselineDir + "/model.gguf";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "model-lab-train-" + Guid.NewGuid().ToString("N"));
    private readonly string _source;
    private readonly string _data;

    public ModelLabTrainingTests()
    {
        _source = Path.Combine(_folder, "source");
        _data = Path.Combine(_folder, "data.jsonl");
        Directory.CreateDirectory(Path.Combine(_source, "scripts", "model-lab"));
        File.WriteAllText(Path.Combine(_source, "scripts", "Test-CandidateModel.ps1"), "# stub\n");
        File.WriteAllText(Path.Combine(_source, "scripts", "model-lab", "train.py"), "# stub, never run in tests\n");
        File.WriteAllText(_data, """{"messages":[{"role":"user","content":"hi"},{"role":"assistant","content":"hello"}]}""" + "\n");
        Directory.CreateDirectory(Path.Combine(_folder, "lab"));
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
        public required ModelLabTrainingService Service { get; init; }
        public required FakeLabWsl Wsl { get; init; }
        public required FakeLabLauncher Launcher { get; init; }
        public required LabJobGate Gate { get; init; }
        public required FakeModelLabRegistrar Registrar { get; init; }
        public required ModelLabFakeOllama Ollama { get; init; }
        public required FakeCardComputer Card { get; init; }
        public required GraphicsCardGuard Guard { get; init; }
    }

    private sealed class FixedDatasets(string? path) : IModelLabDatasets
    {
        public string? PathFor(string datasetId) => datasetId == "ds1" ? path : null;
    }

    /// <summary>A runner that writes its status through the rig's fake WSL and ends at once, with success or failure.</summary>
    private static Func<FakeLabWsl, Action<ProcessStartInfo, FakeLabProcess>> Finishing(Func<string, bool> succeeds) => wsl => (info, process) =>
    {
        string runDir = FakeLabWsl.RunDirOf(info);
        if (succeeds(runDir))
        {
            wsl.WriteStatus(runDir, "done", ggufPath: runDir + "/gguf/" + GgufName);
            process.Finish(0);
        }
        else
        {
            wsl.WriteStatus(runDir, "failed", error: "out of memory");
            process.Finish(1);
        }
    };

    /// <summary>A runner whose baseline comes from the cache, as the runner reports it, and whose trained run exports as usual.</summary>
    private static Func<FakeLabWsl, Action<ProcessStartInfo, FakeLabProcess>> BaselineServedFromCache => wsl => (info, process) =>
    {
        string runDir = FakeLabWsl.RunDirOf(info);
        if (runDir.EndsWith("/baseline", StringComparison.Ordinal))
        {
            wsl.WriteAllText(string.Empty, runDir + "/status.json",
                JsonSerializer.Serialize(new { stage = "done", ggufPath = CachedGguf, baselineCached = true }, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        }
        else
        {
            wsl.WriteStatus(runDir, "done", ggufPath: runDir + "/gguf/" + GgufName);
        }

        process.Finish(0);
    };

    /// <summary>A clock the test moves by hand, so elapsed times and the environment cache need no sleep.</summary>
    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 15, 9, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private Rig Build(
        Func<FakeLabWsl, Action<ProcessStartInfo, FakeLabProcess>>? runner = null,
        Func<bool>? planBusy = null,
        ModelLabTrainingStore? store = null,
        TimeProvider? clock = null,
        FakeCardComputer? card = null,
        FleetNodeDefinition[]? engines = null,
        Func<CancellationToken, Task<ModelLabHardwareView>>? hardware = null,
        FakeLabWsl? files = null)
    {
        FakeLabWsl wsl = files ?? new FakeLabWsl();
        var launcher = new FakeLabLauncher { OnStart = (runner ?? Finishing(_ => true))(wsl) };
        var gate = new LabJobGate();
        var registrar = new FakeModelLabRegistrar();
        var ollama = new ModelLabFakeOllama();
        ollama.Replies[Ps] = (HttpStatusCode.OK, """{"models":[{"name":"qwen3:0.6b"}]}""");
        ollama.Replies[Tags] = (HttpStatusCode.OK, """{"models":[{"name":"qwen3:0.6b"},{"name":"qwen3:8b"}]}""");
        card ??= new FakeCardComputer();
        GraphicsCardGuard guard = card.Guard(engines ?? []);
        var source = new ModelLabSource(Path.Combine(_folder, "lab", "settings.json"));
        source.Save(_source);
        store ??= new ModelLabTrainingStore(Path.Combine(_folder, "lab", "training.json"));
        var service = new ModelLabTrainingService(
            source, gate, launcher, wsl, wsl, registrar,
            new FixedDatasets(_data),
            new ModelLabOllama(TestHttpClientFactory.Shared(ollama)),
            LocalOllama,
            guard,
            store,
            planBusy ?? (() => false),
            ModelLabTrainingPaths.DefaultDistro,
            pollInterval: TimeSpan.FromMilliseconds(5),
            clock: clock ?? TimeProvider.System,
            hardware: hardware);
        return new Rig { Service = service, Wsl = wsl, Launcher = launcher, Gate = gate, Registrar = registrar, Ollama = ollama, Card = card, Guard = guard };
    }

    private static ModelLabTrainingRequest Request(
        string baseModel = "unsloth/Qwen3-0.6B",
        string? stock = null,
        string name = "tiny-tune",
        bool includeBaseline = true,
        int epochs = 1,
        int maxSteps = 0,
        double learningRate = 0.0002,
        int maxSeqLength = 2048,
        string datasetId = "ds1") =>
        new(baseModel, stock, datasetId, name, epochs, maxSteps, learningRate, maxSeqLength, includeBaseline);

    private static async Task<ModelLabTrainingJobView> WaitForEndAsync(ModelLabTrainingService service, string id)
    {
        for (int attempt = 0; attempt < 1000; attempt++)
        {
            ModelLabTrainingJobView view = service.Get(id);
            if (view.Status != ModelLabTrainingStatus.Running) return view;
            await Task.Delay(10);
        }

        throw new TimeoutException("The job did not end.");
    }

    private static async Task WaitForStageAsync(ModelLabTrainingService service, string id, string stage)
    {
        for (int attempt = 0; attempt < 1000; attempt++)
        {
            if (service.Get(id).Stage == stage) return;
            await Task.Delay(10);
        }

        throw new TimeoutException($"The job did not reach {stage}.");
    }

    private static Task<ModelLabException> FailureOfAsync(Func<Task> action) => Assert.ThrowsAsync<ModelLabException>(action);

    private static ModelLabTrainingJob Stored(string jobDir) => new()
    {
        Id = "abc",
        Name = "old",
        BaseModel = "unsloth/Qwen3-0.6B",
        StockModel = "qwen3:0.6b",
        DatasetId = "ds1",
        Status = ModelLabTrainingStatus.Running,
        Stage = "training",
        CreatedUtc = DateTimeOffset.UtcNow,
        Distro = "Ubuntu",
        Home = FakeLabWsl.Home,
        JobDir = jobDir,
        DatasetWslPath = "/mnt/c/data.jsonl",
        ScriptWslPath = "/mnt/c/train.py",
    };

    [Fact]
    public async Task A_baseline_and_a_trained_run_register_two_models_and_unload_this_pc_first()
    {
        Rig rig = Build();

        ModelLabTrainingJobView started = await rig.Service.StartAsync(Request(), CancellationToken.None);
        ModelLabTrainingJobView done = await WaitForEndAsync(rig.Service, started.Id);

        Assert.Equal(ModelLabTrainingStatus.Done, done.Status);
        Assert.Equal(2, rig.Launcher.Started.Count);
        Assert.Equal(new[] { "lab-tiny-tune-base", "lab-tiny-tune" }, rig.Registrar.Registered.Select(entry => entry.Name).ToArray());
        Assert.All(rig.Registrar.Registered, entry => Assert.StartsWith(@"\\wsl.localhost\Ubuntu\home\tester\fleet-modellab\jobs\", entry.GgufPath, StringComparison.Ordinal));
        Assert.Equal(new[] { "baseline", "trained" }, done.Models.Select(model => model.Kind).ToArray());
        Assert.All(done.Models, model => Assert.True(model.ToolsSupported));
        Assert.Null(rig.Gate.HeldBy);

        var unload = rig.Ollama.CallsTo(HttpMethod.Post, Generate);
        Assert.Single(unload);
        Assert.Contains("\"keep_alive\":0", unload[0].Body, StringComparison.Ordinal);

        string trainedJob = rig.Wsl.ReadAllText(string.Empty, FakeLabWsl.JobFileOf(rig.Launcher.Started[1]));
        Assert.Contains(ModelLabTrainingPaths.WslPathOf(_data), trainedJob, StringComparison.Ordinal);
        Assert.Contains("\"train\":true", trainedJob, StringComparison.Ordinal);
        Assert.Contains("\"train\":false", rig.Wsl.ReadAllText(string.Empty, FakeLabWsl.JobFileOf(rig.Launcher.Started[0])), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_the_baseline_only_the_trained_run_starts()
    {
        Rig rig = Build();

        ModelLabTrainingJobView started = await rig.Service.StartAsync(Request(includeBaseline: false), CancellationToken.None);
        ModelLabTrainingJobView done = await WaitForEndAsync(rig.Service, started.Id);

        Assert.Equal(ModelLabTrainingStatus.Done, done.Status);
        Assert.Single(rig.Launcher.Started);
        Assert.Equal(new[] { "trained" }, done.Models.Select(model => model.Kind).ToArray());
    }

    [Fact]
    public async Task A_job_that_ends_done_is_at_stage_done_not_registering()
    {
        Rig rig = Build();

        ModelLabTrainingJobView started = await rig.Service.StartAsync(Request(), CancellationToken.None);
        ModelLabTrainingJobView done = await WaitForEndAsync(rig.Service, started.Id);

        Assert.Equal(ModelLabTrainingStatus.Done, done.Status);
        Assert.Equal("done", done.Stage);
        Assert.Equal("done", rig.Service.Get(started.Id).Stage);
    }

    private const long Gb = 1_000_000_000;

    [Fact]
    public async Task A_distro_drive_under_20_gb_free_refuses_the_job_before_anything_starts()
    {
        Rig rig = Build();
        rig.Wsl.Disk = new LabDiskSpace(19 * Gb, 200 * Gb);

        ModelLabException refused = await Assert.ThrowsAsync<ModelLabException>(() => rig.Service.StartAsync(Request(), CancellationToken.None));

        Assert.Equal(ModelLabFailure.Invalid, refused.Failure);
        Assert.Contains("20 GB", refused.Message, StringComparison.Ordinal);
        Assert.Contains("WSL distro", refused.Message, StringComparison.Ordinal);
        Assert.Empty(rig.Launcher.Started);
        Assert.Empty(rig.Registrar.Registered);
    }

    [Fact]
    public async Task A_lab_folder_drive_under_20_gb_free_refuses_the_job_before_anything_starts()
    {
        Rig rig = Build();
        rig.Wsl.Disk = new LabDiskSpace(200 * Gb, 5 * Gb);

        ModelLabException refused = await Assert.ThrowsAsync<ModelLabException>(() => rig.Service.StartAsync(Request(), CancellationToken.None));

        Assert.Equal(ModelLabFailure.Invalid, refused.Failure);
        Assert.Contains("lab folder", refused.Message, StringComparison.Ordinal);
        Assert.Empty(rig.Launcher.Started);
    }

    [Fact]
    public async Task A_drive_whose_free_space_cannot_be_read_refuses_the_job()
    {
        Rig rig = Build();
        rig.Wsl.Disk = new LabDiskSpace(null, 200 * Gb);

        ModelLabException refused = await Assert.ThrowsAsync<ModelLabException>(() => rig.Service.StartAsync(Request(), CancellationToken.None));

        Assert.Equal(ModelLabFailure.Invalid, refused.Failure);
        Assert.Contains("could not be read", refused.Message, StringComparison.Ordinal);
        Assert.Empty(rig.Launcher.Started);
    }

    [Fact]
    public async Task Exactly_20_gb_free_on_both_drives_is_enough_to_start()
    {
        Rig rig = Build();
        rig.Wsl.Disk = new LabDiskSpace(20 * Gb, 20 * Gb);

        ModelLabTrainingJobView started = await rig.Service.StartAsync(Request(includeBaseline: false), CancellationToken.None);
        await WaitForEndAsync(rig.Service, started.Id);

        Assert.Single(rig.Launcher.Started);
    }

    [Fact]
    public async Task A_failed_baseline_ends_the_job_before_the_trained_run()
    {
        Rig rig = Build(Finishing(_ => false));

        ModelLabTrainingJobView started = await rig.Service.StartAsync(Request(), CancellationToken.None);
        ModelLabTrainingJobView done = await WaitForEndAsync(rig.Service, started.Id);

        Assert.Equal(ModelLabTrainingStatus.Failed, done.Status);
        Assert.Equal("out of memory", done.Error);
        Assert.Single(rig.Launcher.Started);
        Assert.Empty(rig.Registrar.Registered);
    }

    [Fact]
    public async Task A_stop_ends_the_runner_through_wsl_and_the_job_says_stopped()
    {
        Rig rig = Build(wsl => (info, process) =>
        {
            string runDir = FakeLabWsl.RunDirOf(info);
            wsl.WriteAllText(string.Empty, runDir + "/runner.pid", "4242\n");
            wsl.WriteStatus(runDir, "training", step: 3, totalSteps: 10);
        });
        ModelLabTrainingJobView started = await rig.Service.StartAsync(Request(includeBaseline: false), CancellationToken.None);
        await WaitForStageAsync(rig.Service, started.Id, "training");

        await rig.Service.StopAsync(started.Id, CancellationToken.None);
        ModelLabTrainingJobView done = await WaitForEndAsync(rig.Service, started.Id);

        Assert.Equal(ModelLabTrainingStatus.Stopped, done.Status);
        Assert.Contains(rig.Wsl.Commands, command => command.SequenceEqual(new[] { "kill", "-TERM", "4242" }));
        Assert.True(rig.Launcher.Processes[0].Killed);
        Assert.Empty(rig.Registrar.Registered);
    }

    [Fact]
    public async Task A_stop_while_the_gguf_registers_cancels_the_registration_and_the_job_says_stopped()
    {
        Rig rig = Build();
        rig.Registrar.Block = true;
        ModelLabTrainingJobView started = await rig.Service.StartAsync(Request(includeBaseline: false), CancellationToken.None);
        await WaitForStageAsync(rig.Service, started.Id, "registering");

        await rig.Service.StopAsync(started.Id, CancellationToken.None);
        ModelLabTrainingJobView done = await WaitForEndAsync(rig.Service, started.Id);

        Assert.Equal(ModelLabTrainingStatus.Stopped, done.Status);
        Assert.Single(rig.Registrar.Registered);
        Assert.Empty(rig.Registrar.Removed);
        Assert.Empty(done.Models);
    }

    [Fact]
    public async Task A_stop_that_lands_as_the_registration_finishes_removes_the_model_and_the_job_says_stopped()
    {
        Rig rig = Build();
        rig.Registrar.WhileRegistering = () => rig.Service.StopAsync(rig.Service.List().Single().Id, CancellationToken.None);
        ModelLabTrainingJobView started = await rig.Service.StartAsync(Request(includeBaseline: false), CancellationToken.None);

        ModelLabTrainingJobView done = await WaitForEndAsync(rig.Service, started.Id);

        Assert.Equal(ModelLabTrainingStatus.Stopped, done.Status);
        Assert.Equal(new[] { "lab-tiny-tune" }, rig.Registrar.Removed);
        Assert.Empty(done.Models);
    }

    [Fact]
    public async Task A_second_start_is_refused_while_the_gate_is_held_or_a_plan_is_busy()
    {
        Rig rig = Build();
        using LabJobLease held = rig.Gate.TryAcquire("comparison")!;

        ModelLabException gated = await FailureOfAsync(() => rig.Service.StartAsync(Request(), CancellationToken.None));
        Assert.Equal(ModelLabFailure.Conflict, gated.Failure);

        Rig planned = Build(planBusy: () => true);
        ModelLabException busy = await FailureOfAsync(() => planned.Service.StartAsync(Request(), CancellationToken.None));
        Assert.Equal(ModelLabFailure.Conflict, busy.Failure);
        Assert.Empty(planned.Launcher.Started);
    }

    [Fact]
    public async Task Training_is_refused_when_the_environment_is_not_set_up_and_the_bases_say_why()
    {
        Rig rig = Build();
        rig.Wsl.PythonReady = false;

        ModelLabException failure = await FailureOfAsync(() => rig.Service.StartAsync(Request(), CancellationToken.None));
        Assert.Equal(ModelLabFailure.Conflict, failure.Failure);
        Assert.Contains("not set up", failure.Message, StringComparison.Ordinal);

        ModelLabTrainingBasesView bases = await rig.Service.BasesAsync(CancellationToken.None);
        Assert.False(bases.Environment.Ready);
        Assert.NotNull(bases.Environment.Problem);
        Assert.Equal(4, bases.Bases.Count);
        Assert.Empty(rig.Launcher.Started);
    }

    [Fact]
    public async Task A_missing_wsl_is_a_problem_on_the_bases_not_an_error()
    {
        Rig rig = Build();
        rig.Wsl.Missing = true;

        ModelLabTrainingBasesView bases = await rig.Service.BasesAsync(CancellationToken.None);

        Assert.False(bases.Environment.Ready);
        Assert.Equal("WSL is not available on this PC.", bases.Environment.Problem);
    }

    [Theory]
    [InlineData(0, 0.0002, 2048, "epochs must")]
    [InlineData(11, 0.0002, 2048, "epochs must")]
    [InlineData(1, 0.5, 2048, "learningRate must")]
    [InlineData(1, 0.0, 2048, "learningRate must")]
    [InlineData(1, 0.0002, 100, "maxSeqLength must")]
    public async Task Bad_numbers_are_refused_with_a_message_naming_the_field(int epochs, double rate, int sequence, string message)
    {
        Rig rig = Build();

        ModelLabException failure = await FailureOfAsync(() => rig.Service.StartAsync(
            Request(epochs: epochs, learningRate: rate, maxSeqLength: sequence), CancellationToken.None));

        Assert.Equal(ModelLabFailure.Invalid, failure.Failure);
        Assert.Contains(message, failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Unknown_datasets_bad_names_and_bad_base_ids_are_refused()
    {
        Rig rig = Build();

        Assert.Equal(ModelLabFailure.Invalid, (await FailureOfAsync(() => rig.Service.StartAsync(Request(datasetId: "nope"), CancellationToken.None))).Failure);
        Assert.Equal(ModelLabFailure.Invalid, (await FailureOfAsync(() => rig.Service.StartAsync(Request(name: "Bad Name"), CancellationToken.None))).Failure);
        Assert.Equal(ModelLabFailure.Invalid, (await FailureOfAsync(() => rig.Service.StartAsync(Request(baseModel: "nobody"), CancellationToken.None))).Failure);
        Assert.Equal(ModelLabFailure.Invalid, (await FailureOfAsync(() => rig.Service.StartAsync(Request(baseModel: "owner/model", stock: "Not A Model!"), CancellationToken.None))).Failure);
        Assert.Empty(rig.Launcher.Started);
    }

    [Fact]
    public async Task A_custom_base_takes_its_stock_model_and_a_listed_base_refuses_another()
    {
        Rig rig = Build();

        ModelLabTrainingJobView custom = await rig.Service.StartAsync(
            Request(baseModel: "someone/Custom-Model", stock: "qwen3:8b", includeBaseline: false), CancellationToken.None);
        await WaitForEndAsync(rig.Service, custom.Id);
        Assert.Equal("qwen3:8b", rig.Registrar.Registered[0].StockModel);

        ModelLabException mismatch = await FailureOfAsync(() => rig.Service.StartAsync(Request(stock: "qwen3:8b", name: "other"), CancellationToken.None));
        Assert.Equal(ModelLabFailure.Invalid, mismatch.Failure);
    }

    [Fact]
    public async Task A_name_in_use_is_a_conflict_and_delete_removes_its_models_and_files()
    {
        Rig rig = Build();
        ModelLabTrainingJobView first = await rig.Service.StartAsync(Request(includeBaseline: false), CancellationToken.None);
        await WaitForEndAsync(rig.Service, first.Id);

        ModelLabException duplicate = await FailureOfAsync(() => rig.Service.StartAsync(Request(includeBaseline: false), CancellationToken.None));
        Assert.Equal(ModelLabFailure.Conflict, duplicate.Failure);

        await rig.Service.DeleteAsync(first.Id, CancellationToken.None);

        Assert.Equal(new[] { "lab-tiny-tune" }, rig.Registrar.Removed.ToArray());
        Assert.Empty(rig.Wsl.Files);
        Assert.Equal(ModelLabFailure.NotFound, Assert.Throws<ModelLabException>(() => rig.Service.Get(first.Id)).Failure);
    }

    [Fact]
    public async Task A_job_a_restart_found_running_is_interrupted_and_its_runner_is_ended_when_it_is_train_py()
    {
        string jobDir = "/home/tester/fleet-modellab/jobs/abc";
        var store = new ModelLabTrainingStore(Path.Combine(_folder, "lab", "training.json"));
        store.Save(Stored(jobDir));
        Rig rig = Build(store: store);
        rig.Wsl.Files[jobDir + "/trained/runner.pid"] = "4242\n";
        bool ended = false;
        rig.Wsl.Answer = arguments =>
        {
            ended |= arguments[0] == "kill";
            return arguments[0] == "cat" ? new LabWslResult(ended ? 1 : 0, "/usr/bin/python3\0/mnt/c/train.py\0--job\0x") : null;
        };

        await rig.Service.Recovery;

        Assert.Equal(ModelLabTrainingStatus.Interrupted, rig.Service.Get("abc").Status);
        Assert.Contains(rig.Wsl.Commands, command => command.SequenceEqual(new[] { "kill", "-TERM", "4242" }));
    }

    [Fact]
    public async Task A_recovered_pid_that_is_not_train_py_is_left_alone()
    {
        string jobDir = "/home/tester/fleet-modellab/jobs/abc";
        var store = new ModelLabTrainingStore(Path.Combine(_folder, "lab", "training.json"));
        store.Save(Stored(jobDir));
        Rig rig = Build(store: store);
        rig.Wsl.Files[jobDir + "/trained/runner.pid"] = "4242\n";
        rig.Wsl.Answer = arguments => arguments[0] == "cat" ? new LabWslResult(0, "/bin/bash\0") : null;

        await rig.Service.Recovery;

        Assert.Equal(ModelLabTrainingStatus.Interrupted, rig.Service.Get("abc").Status);
        Assert.DoesNotContain(rig.Wsl.Commands, command => command[0] == "kill");
    }

    [Fact]
    public void Paths_map_drives_build_network_paths_and_refuse_odd_input()
    {
        Assert.Equal("/mnt/d/some folder/data.jsonl", ModelLabTrainingPaths.WslPathOf(@"D:\some folder\data.jsonl"));
        Assert.Equal(@"\\wsl.localhost\Ubuntu\home\u\fleet-modellab\gguf.gguf", ModelLabTrainingPaths.UncOf("Ubuntu", "/home/u/fleet-modellab/gguf.gguf"));
        Assert.Equal("/home/u/fleet-modellab/jobs/x", ModelLabTrainingPaths.Join("/home/u/", "fleet-modellab", "jobs", "x"));
        Assert.Throws<ModelLabException>(() => ModelLabTrainingPaths.WslPathOf(@"\\server\share\data.jsonl"));
        Assert.True(ModelLabTrainingPaths.IsCustomBaseId("owner/model.v2"));
        Assert.False(ModelLabTrainingPaths.IsCustomBaseId("../etc/passwd"));
        Assert.False(ModelLabTrainingPaths.IsValidName("Upper"));
        Assert.True(ModelLabTrainingPaths.IsValidDistro("Ubuntu-22.04"));
        Assert.False(ModelLabTrainingPaths.IsValidDistro("Ubuntu; rm"));
        Assert.Equal("123", ModelLabRunnerEnd.ParsePid("123\n"));
        Assert.Null(ModelLabRunnerEnd.ParsePid("1"));
        Assert.Null(ModelLabRunnerEnd.ParsePid("12; rm -rf"));
    }

    [Fact]
    public void The_runner_start_info_is_an_argument_list_and_names_wsl_exe()
    {
        Rig rig = Build();
        var job = Stored("/home/u/fleet-modellab/jobs/abc") with { Home = "/home/u", Distro = "Ubuntu", ScriptWslPath = "/mnt/f/train.py" };

        ProcessStartInfo info = rig.Service.BuildRunnerStartInfo(job, "/home/u/fleet-modellab/jobs/abc/trained/job.json");

        Assert.Equal("wsl.exe", info.FileName);
        Assert.Equal(
            new[] { "-d", "Ubuntu", "--cd", "/home/u/fleet-modellab", "--exec", "/home/u/fleet-modellab/venv/bin/python", "/mnt/f/train.py", "--job", "/home/u/fleet-modellab/jobs/abc/trained/job.json" },
            info.ArgumentList.ToArray());
        Assert.False(info.UseShellExecute);
    }

    [Fact]
    public async Task A_failed_run_keeps_the_last_20_output_lines_and_the_log_path_of_the_run()
    {
        Rig rig = Build(wsl => (info, process) =>
        {
            for (int line = 1; line <= 30; line++)
            {
                process.Output.Add($"line {line}");
            }

            wsl.WriteStatus(FakeLabWsl.RunDirOf(info), "failed");
            process.Finish(1);
        });

        ModelLabTrainingJobView started = await rig.Service.StartAsync(Request(includeBaseline: false), CancellationToken.None);
        ModelLabTrainingJobView done = await WaitForEndAsync(rig.Service, started.Id);

        Assert.Equal(ModelLabTrainingStatus.Failed, done.Status);
        Assert.Equal(Enumerable.Range(11, 20).Select(line => $"line {line}").ToArray(), done.FailureTail);
        Assert.NotNull(done.LogPath);
        Assert.EndsWith("/trained/train.log", done.LogPath, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_done_job_has_no_failure_tail_and_names_the_log_of_its_last_run()
    {
        Rig rig = Build();

        ModelLabTrainingJobView started = await rig.Service.StartAsync(Request(), CancellationToken.None);
        ModelLabTrainingJobView done = await WaitForEndAsync(rig.Service, started.Id);

        Assert.Equal(ModelLabTrainingStatus.Done, done.Status);
        Assert.Empty(done.FailureTail);
        Assert.EndsWith("/trained/train.log", done.LogPath, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_running_job_counts_elapsed_seconds_from_its_start_and_a_finished_job_keeps_its_total()
    {
        var clock = new TestClock();
        Rig rig = Build(wsl => (info, process) => wsl.WriteStatus(FakeLabWsl.RunDirOf(info), "training", step: 3, totalSteps: 10), clock: clock);

        ModelLabTrainingJobView started = await rig.Service.StartAsync(Request(includeBaseline: false), CancellationToken.None);
        await WaitForStageAsync(rig.Service, started.Id, "training");

        clock.Now = clock.Now.AddSeconds(42);
        ModelLabTrainingJobView running = rig.Service.Get(started.Id);
        Assert.Equal(42, running.ElapsedSeconds);
        Assert.EndsWith("/trained/train.log", running.LogPath, StringComparison.Ordinal);

        await rig.Service.StopAsync(started.Id, CancellationToken.None);
        ModelLabTrainingJobView stopped = await WaitForEndAsync(rig.Service, started.Id);
        clock.Now = clock.Now.AddSeconds(100);

        Assert.Equal(42, stopped.ElapsedSeconds);
        Assert.Equal(42, rig.Service.Get(started.Id).ElapsedSeconds);
    }

    [Fact]
    public async Task The_versions_the_runner_reports_reach_the_job_and_the_job_json_uses_the_contract_names()
    {
        Rig rig = Build(wsl => (info, process) =>
        {
            string runDir = FakeLabWsl.RunDirOf(info);
            wsl.WriteAllText(string.Empty, runDir + "/status.json",
                """{"stage":"done","ggufPath":"/x/model.gguf","versions":{"unsloth":"2026.1.1","torch":"2.9.0","llamaCpp":"b13258"}}""");
            process.Finish(0);
        });

        ModelLabTrainingJobView started = await rig.Service.StartAsync(Request(includeBaseline: false), CancellationToken.None);
        ModelLabTrainingJobView done = await WaitForEndAsync(rig.Service, started.Id);

        Assert.Equal(new ModelLabTrainingVersions("2026.1.1", "2.9.0", "b13258"), done.Versions);
        string json = JsonSerializer.Serialize(done, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Contains("\"failureTail\":[]", json, StringComparison.Ordinal);
        Assert.Contains("\"logPath\":", json, StringComparison.Ordinal);
        Assert.Contains("\"elapsedSeconds\":", json, StringComparison.Ordinal);
        Assert.Contains("\"llamaCpp\":\"b13258\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_restart_keeps_the_log_path_that_was_saved_for_a_job_it_marks_interrupted()
    {
        string jobDir = "/home/tester/fleet-modellab/jobs/abc";
        var store = new ModelLabTrainingStore(Path.Combine(_folder, "lab", "training.json"));
        store.Save(Stored(jobDir) with { LogPath = jobDir + "/trained/train.log" });
        Rig rig = Build(store: store);

        await rig.Service.Recovery;

        ModelLabTrainingJobView view = rig.Service.Get("abc");
        Assert.Equal(ModelLabTrainingStatus.Interrupted, view.Status);
        Assert.Equal(jobDir + "/trained/train.log", view.LogPath);
        Assert.Empty(view.FailureTail);
    }

    [Fact]
    public async Task The_environment_check_is_kept_for_60_seconds_and_refresh_asks_wsl_again()
    {
        var clock = new TestClock();
        Rig rig = Build(clock: clock);

        Assert.True((await rig.Service.BasesAsync(CancellationToken.None)).Environment.Ready);
        Assert.Equal(1, PrintenvCount(rig));

        clock.Now = clock.Now.AddSeconds(59);
        await rig.Service.BasesAsync(CancellationToken.None);
        Assert.Equal(1, PrintenvCount(rig));

        clock.Now = clock.Now.AddSeconds(2);
        await rig.Service.BasesAsync(CancellationToken.None);
        Assert.Equal(2, PrintenvCount(rig));

        await rig.Service.BasesAsync(CancellationToken.None, refresh: true);
        Assert.Equal(3, PrintenvCount(rig));
    }

    [Fact]
    public async Task A_start_checks_the_environment_again_even_when_the_kept_answer_is_ready()
    {
        var clock = new TestClock();
        Rig rig = Build(clock: clock);
        Assert.True((await rig.Service.BasesAsync(CancellationToken.None)).Environment.Ready);

        rig.Wsl.PythonReady = false;
        ModelLabException refused = await FailureOfAsync(() => rig.Service.StartAsync(Request(), CancellationToken.None));

        Assert.Equal(ModelLabFailure.Conflict, refused.Failure);
        Assert.Contains("not set up", refused.Message, StringComparison.Ordinal);
        Assert.Empty(rig.Launcher.Started);
        Assert.Equal(2, PrintenvCount(rig));
    }

    [Fact]
    public async Task A_baseline_served_from_the_cache_is_baseline_cached_and_registers_the_cached_file()
    {
        Rig rig = Build(BaselineServedFromCache);

        ModelLabTrainingJobView started = await rig.Service.StartAsync(Request(), CancellationToken.None);
        ModelLabTrainingJobView done = await WaitForEndAsync(rig.Service, started.Id);

        Assert.Equal(ModelLabTrainingStatus.Done, done.Status);
        Assert.True(done.BaselineCached);
        Assert.Equal(ModelLabTrainingPaths.UncOf("Ubuntu", CachedGguf), rig.Registrar.Registered[0].GgufPath);
        Assert.Equal(new[] { "baseline", "trained" }, done.Models.Select(model => model.Kind).ToArray());
        Assert.Contains("\"baselineCached\":true", JsonSerializer.Serialize(done, new JsonSerializerOptions(JsonSerializerDefaults.Web)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_baseline_exported_as_usual_is_not_baseline_cached()
    {
        Rig rig = Build();

        ModelLabTrainingJobView started = await rig.Service.StartAsync(Request(), CancellationToken.None);
        ModelLabTrainingJobView done = await WaitForEndAsync(rig.Service, started.Id);

        Assert.Equal(ModelLabTrainingStatus.Done, done.Status);
        Assert.False(done.BaselineCached);
    }

    [Fact]
    public async Task Deleting_a_job_leaves_the_cached_baseline_it_used()
    {
        Rig rig = Build(BaselineServedFromCache);
        rig.Wsl.WriteAllText(string.Empty, CachedGguf, "gguf");
        rig.Wsl.WriteAllText(string.Empty, CachedBaselineDir + "/meta.json", "{}");
        ModelLabTrainingJobView started = await rig.Service.StartAsync(Request(), CancellationToken.None);
        ModelLabTrainingJobView done = await WaitForEndAsync(rig.Service, started.Id);

        await rig.Service.DeleteAsync(done.Id, CancellationToken.None);

        // Only the cache entry is left: the job's own folder is gone, and the cache sits beside the jobs, not inside one.
        Assert.Equal(
            new[] { CachedBaselineDir + "/meta.json", CachedGguf },
            rig.Wsl.Files.Keys.OrderBy(key => key, StringComparer.Ordinal).ToArray());
        Assert.Equal(new[] { "lab-tiny-tune-base", "lab-tiny-tune" }, rig.Registrar.Removed.ToArray());
    }

    [Fact]
    public async Task The_bases_name_the_current_environment_and_the_default_pins_of_the_trainer()
    {
        Rig rig = Build();
        File.WriteAllText(Path.Combine(_source, "scripts", "model-lab", "runtime.json"), """{"unsloth":"2026.12.9","unsloth_zoo":"2026.12.7","llama_cpp_tag":"b13258"}""");
        rig.Wsl.Answer = CurrentLinkTo("2026.12.9");
        rig.Wsl.Files["/home/tester/fleet-modellab/envs/2026.12.9/runtime.json"] = """{"unsloth":"2026.12.9","unsloth_zoo":"2026.12.6","llama_cpp_tag":"b13171"}""";

        ModelLabTrainingBasesView bases = await rig.Service.BasesAsync(CancellationToken.None);

        Assert.True(bases.Environment.Ready);
        Assert.NotNull(bases.Environment.Runtime);
        Assert.Equal(ModelLabRuntimeStates.Ready, bases.Environment.Runtime.State);
        Assert.Equal("2026.12.9", bases.Environment.Runtime.UnslothVersion);
        Assert.Equal("2026.12.6", bases.Environment.Runtime.UnslothZooVersion);
        Assert.Equal(new ModelLabRuntimePins("2026.12.9", "2026.12.7", "b13258"), bases.Environment.Runtime.Defaults);
    }

    [Fact]
    public async Task A_job_runs_the_python_of_the_current_environment()
    {
        Rig rig = Build();
        rig.Wsl.Answer = CurrentLinkTo("2026.12.9");

        ModelLabTrainingJobView started = await rig.Service.StartAsync(Request(includeBaseline: false), CancellationToken.None);
        await WaitForEndAsync(rig.Service, started.Id);

        Assert.Contains("/home/tester/fleet-modellab/envs/current/bin/python", rig.Launcher.Started[0].ArgumentList);
        Assert.DoesNotContain("/home/tester/fleet-modellab/venv/bin/python", rig.Launcher.Started[0].ArgumentList);
    }

    [Fact]
    public async Task A_start_is_refused_when_neither_the_app_folder_nor_the_source_checkout_holds_the_trainer()
    {
        Rig rig = Build();
        File.Delete(Path.Combine(_source, "scripts", "model-lab", "train.py"));

        ModelLabException failure = await FailureOfAsync(() => rig.Service.StartAsync(Request(), CancellationToken.None));

        Assert.Equal(ModelLabFailure.Invalid, failure.Failure);
        Assert.Contains("not in this build", failure.Message, StringComparison.Ordinal);
        Assert.Empty(rig.Launcher.Started);
    }

    // A WSL answer for the environment's current link: it points at the given version, and nothing else is a link.
    private static Func<IReadOnlyList<string>, LabWslResult?> CurrentLinkTo(string version) => arguments =>
        arguments[0] == "readlink" && arguments[1] == "/home/tester/fleet-modellab/envs/current" ? new LabWslResult(0, version + "\n") : null;

    private static int PrintenvCount(Rig rig) => rig.Wsl.Commands.Count(command => command[0] == "printenv");
}
