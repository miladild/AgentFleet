using System.Net;

namespace AgentFleet.Tests;

// What must be in order before a start, and a graphics card that belongs to the job until it has ended.
public sealed partial class ModelLabTrainingTests
{
    private static readonly Uri LocalOllama = new("http://127.0.0.1:11434/");
    private const string LocalJunie = "http://127.0.0.1:19239/v1";
    private const string LocalStrata = "http://127.0.0.1:8080/v1";

    private static async Task<bool> CardIsFreeAsync(Rig rig)
    {
        using CardLease lease = await rig.Guard.ForEngineAsync(new Uri(LocalJunie), CancellationToken.None);
        return lease.Verdict.Clear;
    }

    private static async Task<ModelLabReadyCheck> CheckAsync(Rig rig, string id, ModelLabTrainingRequest? request = null) =>
        (await rig.Service.ReadyAsync(request ?? Request(), CancellationToken.None)).Checks.Single(check => check.Id == id);

    [Fact]
    public async Task Everything_in_order_is_ready_and_asking_starts_loads_and_unloads_nothing()
    {
        var card = new FakeCardComputer { JunieLoaded = true, StrataLoaded = true };
        Rig rig = Build(card: card, engines: [FakeCardComputer.Junie(LocalJunie), FakeCardComputer.Strata(LocalStrata)]);

        ModelLabReadiness readiness = await rig.Service.ReadyAsync(Request(), CancellationToken.None);

        Assert.True(readiness.Ready, string.Join(" ", readiness.Checks.Where(check => !check.Ok).Select(check => check.Text)));
        Assert.All(readiness.Checks, check => Assert.Null(check.Fix));
        Assert.Contains("Strata", readiness.Checks.Single(check => check.Id == "card").Text, StringComparison.Ordinal);
        Assert.True(card.JunieLoaded && card.StrataLoaded);
        Assert.All(card.Seen, seen => Assert.EndsWith("/status", seen, StringComparison.Ordinal));
        Assert.All(rig.Ollama.Calls, call => Assert.Equal(HttpMethod.Get, call.Method));
        Assert.Empty(rig.Launcher.Started);
        Assert.Empty(rig.Service.List());
        Assert.Null(rig.Gate.HeldBy);
    }

    [Fact]
    public async Task All_reasons_are_there_at_once_and_the_start_is_refused_with_the_first()
    {
        Rig rig = Build(planBusy: () => true);
        rig.Wsl.PythonReady = false;
        rig.Wsl.Disk = new LabDiskSpace(5 * Gb, 200 * Gb);
        rig.Ollama.Replies[Tags] = (HttpStatusCode.OK, """{"models":[]}""");
        using LabJobLease held = rig.Gate.TryAcquire("comparison")!;

        ModelLabReadiness readiness = await rig.Service.ReadyAsync(Request(name: "Bad Name"), CancellationToken.None);
        ModelLabException refused = await FailureOfAsync(() => rig.Service.StartAsync(Request(name: "Bad Name"), CancellationToken.None));

        Assert.False(readiness.Ready);
        Assert.Equal(["engine", "name", "ollama", "disk", "plan", "lab"], readiness.Checks.Where(check => !check.Ok).Select(check => check.Id));
        ModelLabReadyCheck first = readiness.Checks[0];
        Assert.Equal($"{first.Text} {first.Fix}", refused.Message);
    }

    [Theory]
    [InlineData("""{"models":[]}""", HttpStatusCode.OK, "does not have qwen3:0.6b")]
    [InlineData("{}", HttpStatusCode.InternalServerError, "does not answer")]
    public async Task An_ollama_that_could_not_take_the_finished_model_refuses_the_start_and_not_only_the_end(string tags, HttpStatusCode status, string reason)
    {
        Rig rig = Build();
        rig.Ollama.Replies[Tags] = (status, tags);

        ModelLabException refused = await FailureOfAsync(() => rig.Service.StartAsync(Request(), CancellationToken.None));

        Assert.Equal(ModelLabFailure.Conflict, refused.Failure);
        Assert.Contains(reason, refused.Message, StringComparison.Ordinal);
        Assert.False((await CheckAsync(rig, "ollama")).Ok);
        Assert.Empty(rig.Launcher.Started);
    }

    [Fact]
    public async Task A_hub_whose_models_cannot_be_registered_is_said_before_the_training()
    {
        Rig rig = Build();
        rig.Registrar.NoOllama = "The hub does not use the Ollama API.";

        ModelLabReadyCheck check = await CheckAsync(rig, "ollama");

        Assert.False(check.Ok);
        Assert.Equal("The hub does not use the Ollama API.", check.Text);
    }

    [Theory]
    [InlineData("lab-tiny-tune:latest", true, false)]
    [InlineData("lab-tiny-tune-base:latest", true, false)]
    [InlineData("lab-tiny-tune-base:latest", false, true)]
    public async Task A_name_whose_models_ollama_already_has_is_not_free(string existing, bool includeBaseline, bool free)
    {
        Rig rig = Build();
        rig.Ollama.Replies[Tags] = (HttpStatusCode.OK, $$"""{"models":[{"name":"qwen3:0.6b"},{"name":"{{existing}}"}]}""");

        Assert.Equal(free, (await CheckAsync(rig, "name", Request(includeBaseline: includeBaseline))).Ok);
    }

    [Theory]
    [InlineData("someone/unknown-model", "q8_0", true, 20)]
    [InlineData("unsloth/Qwen3-0.6B", "q4_k_m", true, 20)]
    [InlineData("unsloth/Qwen3.5-9B", "q4_k_m", false, 48)]
    [InlineData("unsloth/Qwen3.5-9B", "q4_k_m", true, 53)]
    [InlineData("unsloth/Qwen3.5-9B", "q8_0", true, 61)]
    public async Task The_disk_check_asks_for_what_the_model_needs(string baseModel, string compression, bool includeBaseline, int gigabytes)
    {
        Rig rig = Build();
        ModelLabTrainingRequest request = Request(baseModel: baseModel, stock: ModelLabTrainingBases.All.FirstOrDefault(entry => entry.Id == baseModel)?.StockModel ?? "qwen3:0.6b", includeBaseline: includeBaseline) with { Compression = compression };

        rig.Wsl.Disk = new LabDiskSpace(gigabytes * Gb, 900 * Gb);
        Assert.True((await CheckAsync(rig, "disk", request)).Ok);

        rig.Wsl.Disk = new LabDiskSpace(900 * Gb, (gigabytes - 1) * Gb);
        ModelLabReadyCheck tooSmall = await CheckAsync(rig, "disk", request);
        Assert.False(tooSmall.Ok);
        Assert.Contains($"{gigabytes} GB free", tooSmall.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_job_clears_every_engine_off_the_card_and_keeps_it_until_it_has_ended()
    {
        var card = new FakeCardComputer { JunieLoaded = true, StrataLoaded = true, OllamaLoaded = true };
        bool? clearAtStart = null;
        Rig rig = Build(
            wsl => (info, _) =>
            {
                clearAtStart = !card.JunieLoaded && !card.StrataLoaded && !card.OllamaLoaded;
                wsl.WriteStatus(FakeLabWsl.RunDirOf(info), "training");
            },
            card: card, engines: [FakeCardComputer.Junie(LocalJunie), FakeCardComputer.Strata(LocalStrata)]);

        ModelLabTrainingJobView started = await rig.Service.StartAsync(Request(includeBaseline: false), CancellationToken.None);
        await WaitForStageAsync(rig.Service, started.Id, "training");

        Assert.True(clearAtStart);
        Assert.False(await CardIsFreeAsync(rig));
        Assert.False((await CheckAsync(rig, "card", Request(name: "other"))).Ok);

        await rig.Service.StopAsync(started.Id, CancellationToken.None);
        await WaitForEndAsync(rig.Service, started.Id);
        Assert.True(await CardIsFreeAsync(rig));
    }

    [Fact]
    public async Task An_engine_that_does_not_give_the_card_back_refuses_the_start_with_the_reason_and_nothing_stays_held()
    {
        var card = new FakeCardComputer { JunieLoaded = true, JunieBusyUnloads = int.MaxValue };
        Rig rig = Build(card: card, engines: [FakeCardComputer.Junie(LocalJunie)]);

        ModelLabException refused = await FailureOfAsync(() => rig.Service.StartAsync(Request(), CancellationToken.None));

        Assert.Equal(ModelLabFailure.Conflict, refused.Failure);
        Assert.Contains("Junie Local", refused.Message, StringComparison.Ordinal);
        Assert.Empty(rig.Launcher.Started);
        Assert.Empty(rig.Service.List());
        Assert.Null(rig.Gate.HeldBy);
        Assert.True(await CardIsFreeAsync(rig));
    }

    [Fact]
    public async Task The_card_is_given_back_after_success_a_failure_an_exception_and_a_start_that_breaks_off()
    {
        Rig good = Build();
        await RunAsync(good, Request(name: "one"));
        Assert.True(await CardIsFreeAsync(good));

        Rig failing = Build(FailingWith("odd"));
        await RunAsync(failing, Request(name: "two"));
        Assert.True(await CardIsFreeAsync(failing));

        Rig throwing = Build(_ => (_, _) => throw new InvalidOperationException("wsl.exe did not start."));
        Assert.Equal(ModelLabTrainingStatus.Failed, (await RunAsync(throwing, Request(name: "three"))).Status);
        Assert.True(await CardIsFreeAsync(throwing));

        Rig broken = Build();
        broken.Ollama.Replies[Ps] = (HttpStatusCode.InternalServerError, "{}");
        await FailureOfAsync(() => broken.Service.StartAsync(Request(name: "four"), CancellationToken.None));
        Assert.True(await CardIsFreeAsync(broken));
        Assert.Null(broken.Gate.HeldBy);
    }

    [Fact]
    public async Task A_stopped_job_keeps_the_card_until_its_runner_has_really_ended()
    {
        Rig rig = Build(wsl => (info, _) =>
        {
            string runDir = FakeLabWsl.RunDirOf(info);
            wsl.WriteAllText(string.Empty, runDir + "/runner.pid", "4242\n");
            wsl.WriteStatus(runDir, "training");
        });
        bool ended = false;
        int looks = 0;
        rig.Wsl.Answer = arguments =>
        {
            if (arguments[0] != "cat") return null;
            looks++;
            return Volatile.Read(ref ended) ? new LabWslResult(1, string.Empty) : new LabWslResult(0, "python\0/mnt/c/train.py\0");
        };
        ModelLabTrainingJobView started = await rig.Service.StartAsync(Request(includeBaseline: false), CancellationToken.None);
        await WaitForStageAsync(rig.Service, started.Id, "training");

        await rig.Service.StopAsync(started.Id, CancellationToken.None);
        await WaitUntilAsync(() => looks > 1);
        Assert.NotNull(rig.Guard.LabJobOn(LocalOllama));

        Volatile.Write(ref ended, true);
        await WaitForEndAsync(rig.Service, started.Id);
        Assert.True(await CardIsFreeAsync(rig));
        Assert.Single(rig.Wsl.Commands, command => command[0] == "kill" && command[1] == "-TERM");
    }

    [Fact]
    public async Task After_a_restart_nothing_gets_the_card_until_the_old_runner_has_ended()
    {
        const string jobDir = "/home/tester/fleet-modellab/jobs/abc";
        var store = new ModelLabTrainingStore(Path.Combine(_folder, "lab", "training.json"));
        store.Save(Stored(jobDir));
        var wsl = new FakeLabWsl();
        wsl.Files[jobDir + "/trained/runner.pid"] = "4242\n";
        using var looked = new ManualResetEventSlim();
        using var goOn = new ManualResetEventSlim();
        wsl.Answer = arguments =>
        {
            if (arguments[0] != "cat") return null;
            looked.Set();
            goOn.Wait(TimeSpan.FromSeconds(10));
            return new LabWslResult(1, string.Empty);
        };

        Rig rig = Build(store: store, files: wsl);
        Assert.True(looked.Wait(TimeSpan.FromSeconds(10)));
        Assert.False(await CardIsFreeAsync(rig));

        goOn.Set();
        await rig.Service.Recovery;
        Assert.True(await CardIsFreeAsync(rig));
    }

    [Fact]
    public async Task A_second_restart_while_a_runner_is_being_ended_ends_it_again()
    {
        const string jobDir = "/home/tester/fleet-modellab/jobs/abc";
        var store = new ModelLabTrainingStore(Path.Combine(_folder, "lab", "training.json"));
        store.Save(Stored(jobDir) with { Status = ModelLabTrainingStatus.Interrupted, RunnerMayRun = true });
        var wsl = new FakeLabWsl();
        wsl.Files[jobDir + "/trained/runner.pid"] = "4242\n";
        wsl.Answer = RunsUntilKilled();

        Rig rig = Build(store: store, files: wsl);
        await rig.Service.Recovery;

        Assert.Contains(wsl.Commands, command => command[0] == "kill");
        Assert.False(store.Find("abc")!.RunnerMayRun);
        Assert.True(await CardIsFreeAsync(rig));
    }

    [Fact]
    public async Task The_card_is_kept_while_WSL_does_not_say_whether_the_runner_has_ended()
    {
        const string jobDir = "/home/tester/fleet-modellab/jobs/abc";
        var store = new ModelLabTrainingStore(Path.Combine(_folder, "lab", "training.json"));
        store.Save(Stored(jobDir));
        var wsl = new FakeLabWsl();
        wsl.Files[jobDir + "/trained/runner.pid"] = "4242\n";
        int looks = 0;
        GraphicsCardGuard? guard = null;
        var heldAtLook = new List<bool>();
        wsl.Answer = arguments =>
        {
            if (arguments[0] != "cat") return null;
            if (Volatile.Read(ref guard) is { } known) heldAtLook.Add(known.LabJobOn(LocalOllama) is not null);
            // Ended by the time limit twice, then still there, then gone.
            return ++looks switch
            {
                1 or 2 => new LabWslResult(-1, string.Empty),
                3 => new LabWslResult(0, "python\0/mnt/c/train.py\0"),
                _ => new LabWslResult(1, string.Empty),
            };
        };

        Rig rig = Build(store: store, files: wsl);
        Volatile.Write(ref guard, rig.Guard);
        await rig.Service.Recovery;

        Assert.Equal(4, looks);
        Assert.DoesNotContain(false, heldAtLook);
        Assert.Contains(wsl.Commands, command => command.SequenceEqual(["kill", "-TERM", "4242"]));
        Assert.True(await CardIsFreeAsync(rig));
    }

    [Fact]
    public async Task A_runner_that_ignores_the_request_to_end_is_killed_and_waited_for()
    {
        var wsl = new FakeLabWsl();
        wsl.Files["/run/runner.pid"] = "4242\n";
        bool killed = false;
        int looksAfterKill = 0;
        wsl.Answer = arguments =>
        {
            killed |= arguments[0] == "kill" && arguments[1] == "-KILL";
            if (arguments[0] != "cat") return null;
            return killed && ++looksAfterKill > 2 ? new LabWslResult(1, string.Empty) : new LabWslResult(0, "python\0train.py\0");
        };

        await new ModelLabRunnerEnd(wsl, wsl, TimeSpan.FromMilliseconds(1)).EndAsync("Ubuntu", "/run", terminate: true);

        Assert.Equal(new[] { "-TERM", "-KILL" }, wsl.Commands.Where(command => command[0] == "kill").Select(command => command[1]));
        Assert.Equal(3, looksAfterKill);
    }

    [Fact]
    public async Task A_card_that_another_program_fills_refuses_the_start_and_nothing_stays_held()
    {
        var card = new FakeCardComputer { Memory = () => new CardMemoryReading(true, new CardMemory(9000, 16376)) };
        Rig rig = Build(card: card);

        ModelLabException refused = await FailureOfAsync(() => rig.Service.StartAsync(Request(), CancellationToken.None));

        Assert.Equal(ModelLabFailure.Conflict, refused.Failure);
        Assert.Contains("9000 of 16376 MiB", refused.Message, StringComparison.Ordinal);
        Assert.Empty(rig.Launcher.Started);
        Assert.Empty(rig.Service.List());
        Assert.Null(rig.Gate.HeldBy);
        Assert.Null(rig.Guard.LabJobOn(LocalOllama));
    }

    [Theory]
    [InlineData("unsloth/Qwen3.5-9B", true, 2, 16.0, "Keep an untouched copy")]
    [InlineData("unsloth/Qwen3-8B", true, 2, 16.0, "Keep an untouched copy")]
    [InlineData("unsloth/Qwen3.5-9B", false, 4, 16.0, "longest example")]
    [InlineData("unsloth/Qwen3.5-9B", false, 2, 16.0, null)]
    [InlineData("unsloth/Qwen3.5-9B", true, 2, 24.0, null)]
    [InlineData("unsloth/Qwen3.5-4B", true, 2, 16.0, null)]
    [InlineData("unsloth/Qwen3.5-9B", true, 4, null, null)]
    [InlineData("someone/unknown-model", true, 4, 16.0, null)]
    public async Task A_job_that_needs_more_graphics_memory_than_the_card_has_is_refused_with_the_setting_to_change(
        string baseModel, bool includeBaseline, int batchSize, double? cardGb, string? setting)
    {
        Rig rig = Build(hardware: _ => Task.FromResult(new ModelLabHardwareView("card", cardGb, 64, 500)));
        ModelLabTrainingRequest request = Request(baseModel: baseModel,
            stock: ModelLabTrainingBases.All.FirstOrDefault(entry => entry.Id == baseModel)?.StockModel ?? "qwen3:0.6b",
            includeBaseline: includeBaseline, maxSeqLength: 8192) with { BatchSize = batchSize };

        ModelLabReadyCheck check = await CheckAsync(rig, "card", request);

        Assert.Equal(setting is null, check.Ok);
        if (setting is not null)
        {
            Assert.Contains("the card has 16 GB", check.Text, StringComparison.Ordinal);
            Assert.Contains(setting, check.Fix, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void The_graphics_memory_that_learning_needs_is_the_figure_the_page_shows() =>
        Assert.Equal(10.238, ModelLabCardNeed.LearningGb(ModelLabModelSizes.Find("unsloth/Qwen3.5-9B")!, loraRank: 16, batchSize: 2, maxSeqLength: 2048), 3);

    [Fact]
    public async Task A_card_that_fills_up_during_the_run_ends_the_runner_and_the_job_says_why()
    {
        int used = 1900;
        int reads = 0;
        var clock = new ManualClock();
        var card = new FakeCardComputer
        {
            Memory = () =>
            {
                Interlocked.Increment(ref reads);
                return new CardMemoryReading(true, new CardMemory(Volatile.Read(ref used), 16376));
            }
        };
        Rig rig = Build(RunsOn, clock: clock, card: card);
        rig.Wsl.Answer = RunsUntilKilled();
        ModelLabTrainingJobView started = await rig.Service.StartAsync(Request(includeBaseline: false), CancellationToken.None);
        await WaitForStageAsync(rig.Service, started.Id, "training");

        Volatile.Write(ref used, 16200);
        int before = Volatile.Read(ref reads);
        clock.Advance(ModelLabRunnerWatch.LookEvery);
        await WaitUntilAsync(() => Volatile.Read(ref reads) == before + 1);
        Assert.Equal(ModelLabTrainingStatus.Running, rig.Service.Get(started.Id).Status);
        clock.Advance(ModelLabRunnerWatch.LookEvery);
        ModelLabTrainingJobView done = await WaitForEndAsync(rig.Service, started.Id);

        Assert.Equal(ModelLabTrainingStatus.Failed, done.Status);
        Assert.Contains("16200 of 16376 MiB", done.Error, StringComparison.Ordinal);
        Assert.Single(rig.Wsl.Commands, command => command.SequenceEqual(["kill", "-TERM", "4242"]));
        Assert.True(rig.Launcher.Processes[0].Killed);
        Assert.Empty(rig.Registrar.Registered);
        Assert.Null(rig.Guard.LabJobOn(LocalOllama));
    }

    // A runner that has written its process id and goes on learning.
    private static Action<System.Diagnostics.ProcessStartInfo, FakeLabProcess> RunsOn(FakeLabWsl wsl) => (info, _) =>
    {
        string runDir = FakeLabWsl.RunDirOf(info);
        wsl.WriteAllText(string.Empty, runDir + "/runner.pid", "4242\n");
        wsl.WriteStatus(runDir, "training");
    };

    // A runner that is there until it is told to end.
    private static Func<IReadOnlyList<string>, LabWslResult?> RunsUntilKilled()
    {
        bool ended = false;
        return arguments =>
        {
            ended |= arguments[0] == "kill";
            return arguments[0] == "cat" ? new LabWslResult(ended ? 1 : 0, "python\0/mnt/c/train.py\0") : null;
        };
    }
}
