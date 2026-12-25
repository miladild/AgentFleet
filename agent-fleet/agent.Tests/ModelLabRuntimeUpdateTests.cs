using System.Diagnostics;
using System.Net;
using System.Text.Json;

namespace AgentFleet.Tests;

public sealed class ModelLabRuntimeUpdateTests : IDisposable
{
    private const string LabHome = "/home/tester/fleet-modellab";
    private const string Envs = LabHome + "/envs";
    private const string Current = Envs + "/current";
    private const string Previous = Envs + "/previous";
    private const string Manifest = """{"unsloth":"2026.12.9","unsloth_zoo":"2026.12.7","llama_cpp_tag":"b13258"}""";
    private const string Shipped = """{"unsloth":"2026.12.9","unsloth_zoo":"2026.12.7","llama_cpp_tag":"b13258"}""";
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "model-lab-update-" + Guid.NewGuid().ToString("N"));
    private readonly string _source;

    public ModelLabRuntimeUpdateTests()
    {
        _source = Path.Combine(_folder, "source");
        string folder = Path.Combine(_source, "scripts", "model-lab");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(_source, "scripts", "Test-CandidateModel.ps1"), "# stub\n");
        File.WriteAllText(Path.Combine(folder, "setup.sh"), "# stub, never run in tests\n");
        File.WriteAllText(Path.Combine(folder, "train.py"), "# stub, never run in tests\n");
        File.WriteAllText(Path.Combine(folder, "runtime.json"), Shipped);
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
        public required ModelLabRuntimeUpdateService Service { get; init; }
        public required FakeLabWsl Wsl { get; init; }
        public required FakeLabLauncher Launcher { get; init; }
        public required LabJobGate Gate { get; init; }
        public required ModelLabRuntimeUpdateStore Store { get; init; }
        public required List<bool> Changes { get; init; }
        public required List<string> CardEvents { get; init; }
    }

    private Rig Build(
        FakeLabWsl? wsl = null,
        Action<ProcessStartInfo, FakeLabProcess>? onStart = null,
        Func<bool>? planBusy = null,
        ModelLabRuntimeUpdateStore? store = null,
        FakePyPi? pypi = null,
        CardVerdict? card = null)
    {
        wsl ??= new FakeLabWsl();
        var launcher = new FakeLabLauncher { OnStart = onStart ?? Passing(wsl) };
        var gate = new LabJobGate();
        var cardEvents = new List<string>();
        var source = new ModelLabSource(Path.Combine(_folder, "lab", "settings.json"));
        source.Save(_source);
        store ??= new ModelLabRuntimeUpdateStore(Path.Combine(_folder, "lab", "runtime-update.json"));
        var changes = new List<bool>();
        var service = new ModelLabRuntimeUpdateService(
            source, gate, launcher, wsl, wsl,
            _ =>
            {
                cardEvents.Add("taken");
                return Task.FromResult(new CardLease(card ?? CardVerdict.Free, () => cardEvents.Add("given back")));
            },
            () =>
            {
                cardEvents.Add("blocked");
                return new CardLease(CardVerdict.Free, () => cardEvents.Add("given back"));
            },
            store,
            new PyPiReleases(new HttpClient(pypi ?? new FakePyPi())),
            planBusy ?? (() => false),
            ModelLabTrainingPaths.DefaultDistro,
            () => changes.Add(true),
            cardPatience: TimeSpan.FromMilliseconds(50),
            pause: TimeSpan.FromMilliseconds(5));
        return new Rig { Service = service, Wsl = wsl, Launcher = launcher, Gate = gate, Store = store, Changes = changes, CardEvents = cardEvents };
    }

    // The links in use: the current and previous targets as readlink answers them, and stat reports a GGUF of 2 KB.
    private static FakeLabWsl WithLinks(string? current, string? previous)
    {
        var links = new Dictionary<string, string>(StringComparer.Ordinal);
        if (current is not null) links[Current] = current;
        if (previous is not null) links[Previous] = previous;
        var wsl = new FakeLabWsl
        {
            Answer = arguments => arguments[0] switch
            {
                "readlink" => links.TryGetValue(arguments[1], out string? target) ? new LabWslResult(0, target + "\n") : new LabWslResult(1, string.Empty),
                "stat" => new LabWslResult(0, "2048\n"),
                _ => null,
            },
        };
        if (current is not null) wsl.Files[Envs + "/" + current + "/runtime.json"] = Manifest;
        return wsl;
    }

    // A runner that answers as the real one does on a good run; the setup script ends with the given code.
    private static Action<ProcessStartInfo, FakeLabProcess> Passing(FakeLabWsl wsl, int setupCode = 0, string masking = "responses-only") => (info, process) =>
    {
        if (IsSetup(info))
        {
            process.Finish(setupCode);
            return;
        }

        string jobDir = FakeLabWsl.RunDirOf(info);
        string status = JsonSerializer.Serialize(
            new { stage = "done", lossMasking = masking, ggufPath = jobDir + "/gguf/model-q8_0.gguf", error = (string?)null }, Web);
        wsl.WriteAllText(string.Empty, jobDir + "/status.json", status);
        process.Finish(0);
    };

    private static bool IsSetup(ProcessStartInfo info) => info.ArgumentList.Contains("bash");

    private static async Task<RuntimeUpdateView> WaitForEndAsync(ModelLabRuntimeUpdateService service)
    {
        for (int attempt = 0; attempt < 1000; attempt++)
        {
            RuntimeUpdateView? view = service.Latest();
            if (view is not null && view.Status != ModelLabTrainingStatus.Running) return view;
            await Task.Delay(10);
        }

        throw new TimeoutException("The update did not end.");
    }

    private static async Task WaitForStartsAsync(FakeLabLauncher launcher, int count)
    {
        for (int attempt = 0; attempt < 1000; attempt++)
        {
            if (launcher.Started.Count >= count) return;
            await Task.Delay(10);
        }

        throw new TimeoutException("The process did not start.");
    }

    // The link and file commands, as text, in order: the moves a switch or a rollback makes.
    private static List<string> Moves(FakeLabWsl wsl) =>
        wsl.Commands.Where(command => command[0] is "ln" or "mv" or "rm").Select(command => string.Join(" ", command)).ToList();

    private static string Args(ProcessStartInfo info) => string.Join(" ", info.ArgumentList);

    [Fact]
    public async Task A_passing_update_builds_tests_and_switches_the_links_then_keeps_only_current_and_previous()
    {
        FakeLabWsl wsl = WithLinks(current: "2026.12.9", previous: "2026.11.1");
        Rig rig = Build(wsl);

        RuntimeUpdateView started = await rig.Service.StartAsync(new RuntimeUpdateRequest("2026.12.10", "2026.12.8"), CancellationToken.None);
        RuntimeUpdateView done = await WaitForEndAsync(rig.Service);

        Assert.Equal(ModelLabTrainingStatus.Running, started.Status);
        Assert.Equal(ModelLabTrainingStatus.Done, done.Status);
        Assert.Equal(ModelLabRuntimeUpdateStages.Done, done.Stage);
        Assert.Null(done.Error);
        Assert.Single(rig.Changes);

        // The setup gets the versions and the llama.cpp tag in use; the test runs the new environment's Python on the shipped runner.
        Assert.Contains($"--env {Envs}/2026.12.10", Args(rig.Launcher.Started[0]));
        Assert.Contains("--unsloth 2026.12.10 --unsloth-zoo 2026.12.8 --llama-ref b13258", Args(rig.Launcher.Started[0]));
        Assert.Contains($"{Envs}/2026.12.10/bin/python", Args(rig.Launcher.Started[1]));

        // The earlier link takes the environment in use first, then the current link takes the new one.
        Assert.Equal(new[]
        {
            $"rm -f -- {Previous}.next",
            $"ln -s -- 2026.12.9 {Previous}.next",
            $"mv -T -- {Previous}.next {Previous}",
            $"rm -f -- {Current}.next",
            $"ln -s -- 2026.12.10 {Current}.next",
            $"mv -T -- {Current}.next {Current}",
        }, Moves(wsl));

        // The record of the new environment names its pins, and the folder that was previous before is removed.
        Assert.Equal(new ModelLabRuntimePins("2026.12.10", "2026.12.8", "b13258"), ModelLabRuntimeManifest.Parse(wsl.Files[Envs + "/2026.12.10/runtime.json"]));
        Assert.Contains(Envs + "/2026.11.1", wsl.DeletedDirectories);
        Assert.DoesNotContain(Envs + "/2026.12.9", wsl.DeletedDirectories);
        Assert.DoesNotContain(LabHome + "/venv", wsl.DeletedDirectories);
        Assert.Contains(LabHome + "/jobs/update-" + started.Id, wsl.DeletedDirectories);
    }

    [Fact]
    public async Task A_test_run_that_does_not_train_on_the_answers_only_fails_and_the_new_environment_is_removed()
    {
        FakeLabWsl wsl = WithLinks(current: "2026.12.9", previous: null);
        Rig rig = Build(wsl, onStart: Passing(wsl, masking: "full-text"));

        await rig.Service.StartAsync(new RuntimeUpdateRequest("2026.12.10", "2026.12.8"), CancellationToken.None);
        RuntimeUpdateView done = await WaitForEndAsync(rig.Service);

        Assert.Equal(ModelLabTrainingStatus.Failed, done.Status);
        Assert.Equal(ModelLabRuntimeUpdateStages.Testing, done.Stage);
        Assert.Contains("whole text", done.Error);
        Assert.Contains(Envs + "/2026.12.10", wsl.DeletedDirectories);
        Assert.Empty(Moves(wsl).Where(command => command.StartsWith("mv", StringComparison.Ordinal)));
        Assert.Empty(rig.Changes);
    }

    [Fact]
    public async Task A_graphics_card_that_is_not_given_back_fails_the_update_before_the_test_run()
    {
        FakeLabWsl wsl = WithLinks(current: "2026.12.9", previous: null);
        Rig rig = Build(wsl, card: new CardVerdict(false, [], "The other engine is busy."));

        await rig.Service.StartAsync(new RuntimeUpdateRequest("2026.12.10", "2026.12.8"), CancellationToken.None);
        RuntimeUpdateView done = await WaitForEndAsync(rig.Service);

        Assert.Equal(ModelLabTrainingStatus.Failed, done.Status);
        Assert.Contains("The other engine is busy.", done.Error);
        Assert.DoesNotContain(rig.Launcher.Started, info => !IsSetup(info));
        Assert.Contains(Envs + "/2026.12.10", wsl.DeletedDirectories);
    }

    [Fact]
    public async Task A_setup_that_fails_keeps_its_last_output_lines_and_runs_no_test()
    {
        FakeLabWsl wsl = WithLinks(current: "2026.12.9", previous: null);
        Rig rig = Build(wsl, onStart: (info, process) =>
        {
            process.Output.Add("error: no matching distribution found for unsloth==2026.12.10");
            process.Finish(1);
        });

        await rig.Service.StartAsync(new RuntimeUpdateRequest("2026.12.10", "2026.12.8"), CancellationToken.None);
        RuntimeUpdateView done = await WaitForEndAsync(rig.Service);

        Assert.Equal(ModelLabTrainingStatus.Failed, done.Status);
        Assert.Equal(ModelLabRuntimeUpdateStages.Installing, done.Stage);
        Assert.Contains("exit code 1", done.Error);
        Assert.Contains("error: no matching distribution found for unsloth==2026.12.10", done.FailureTail);
        Assert.Single(rig.Launcher.Started);
        Assert.Contains(Envs + "/2026.12.10", wsl.DeletedDirectories);
        Assert.Contains(LabHome + "/jobs/update-" + done.Id, wsl.DeletedDirectories);
        Assert.Empty(Moves(wsl).Where(command => command.StartsWith("mv", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Stop_during_the_setup_ends_it_removes_the_new_environment_and_leaves_the_current_one()
    {
        FakeLabWsl wsl = WithLinks(current: "2026.12.9", previous: null);
        Rig rig = Build(wsl, onStart: (_, _) => { });

        await rig.Service.StartAsync(new RuntimeUpdateRequest("2026.12.10", "2026.12.8"), CancellationToken.None);
        await WaitForStartsAsync(rig.Launcher, 1);
        RuntimeUpdateView stopping = await rig.Service.StopAsync(CancellationToken.None);
        RuntimeUpdateView done = await WaitForEndAsync(rig.Service);

        Assert.Equal(ModelLabTrainingStatus.Running, stopping.Status);
        Assert.Equal(ModelLabTrainingStatus.Stopped, done.Status);
        Assert.True(rig.Launcher.Processes[0].Killed);
        Assert.Contains(Envs + "/2026.12.10", wsl.DeletedDirectories);
        Assert.Empty(Moves(wsl));
        Assert.Empty(rig.Changes);
    }

    [Fact]
    public async Task Stop_during_the_test_run_ends_the_runner_and_removes_the_new_environment()
    {
        FakeLabWsl wsl = WithLinks(current: "2026.12.9", previous: null);
        Rig rig = Build(wsl, onStart: (info, process) =>
        {
            if (IsSetup(info)) process.Finish(0);
        });

        await rig.Service.StartAsync(new RuntimeUpdateRequest("2026.12.10", "2026.12.8"), CancellationToken.None);
        await WaitForStartsAsync(rig.Launcher, 2);
        await rig.Service.StopAsync(CancellationToken.None);
        RuntimeUpdateView done = await WaitForEndAsync(rig.Service);

        Assert.Equal(ModelLabTrainingStatus.Stopped, done.Status);
        Assert.Equal(ModelLabRuntimeUpdateStages.Testing, done.Stage);
        Assert.True(rig.Launcher.Processes[1].Killed);
        Assert.Contains(Envs + "/2026.12.10", wsl.DeletedDirectories);
        Assert.Empty(Moves(wsl));
    }

    [Fact]
    public async Task Stop_when_no_update_runs_is_refused()
    {
        Rig rig = Build(WithLinks(current: "2026.12.9", previous: null));

        ModelLabException refused = await Assert.ThrowsAsync<ModelLabException>(() => rig.Service.StopAsync(CancellationToken.None));

        Assert.Equal(ModelLabFailure.Conflict, refused.Failure);
    }

    [Fact]
    public async Task A_second_update_is_refused_while_one_runs()
    {
        Rig rig = Build(WithLinks(current: "2026.12.9", previous: null), onStart: (_, _) => { });
        await rig.Service.StartAsync(new RuntimeUpdateRequest("2026.12.10", "2026.12.8"), CancellationToken.None);

        ModelLabException refused = await Assert.ThrowsAsync<ModelLabException>(() =>
            rig.Service.StartAsync(new RuntimeUpdateRequest("2026.12.11", "2026.12.9"), CancellationToken.None));

        Assert.Equal(ModelLabFailure.Conflict, refused.Failure);
        await rig.Service.StopAsync(CancellationToken.None);
        await WaitForEndAsync(rig.Service);
    }

    [Fact]
    public async Task A_backend_restart_mid_update_marks_it_interrupted_and_removes_its_half_environment_without_touching_the_current_one()
    {
        var store = new ModelLabRuntimeUpdateStore(Path.Combine(_folder, "lab", "runtime-update.json"));
        store.Save(InterruptedCandidate("2026.12.10"));
        FakeLabWsl wsl = WithLinks(current: "2026.12.9", previous: "2026.11.1");
        Rig rig = Build(wsl, store: store);

        await rig.Service.Recovery;

        RuntimeUpdateView? latest = rig.Service.Latest();
        Assert.Equal(ModelLabTrainingStatus.Interrupted, latest!.Status);
        Assert.Contains(Envs + "/2026.12.10", wsl.DeletedDirectories);
        Assert.DoesNotContain(Envs + "/2026.12.9", wsl.DeletedDirectories);
        Assert.Empty(Moves(wsl));

        ModelLabRuntimeStatus status = await new ModelLabRuntimeProbe(wsl, wsl).ProbeAsync("Ubuntu", FakeLabWsl.Home, CancellationToken.None);
        Assert.Equal(ModelLabRuntimeStates.Ready, status.State);
        Assert.Equal("2026.12.9", status.UnslothVersion);
    }

    [Fact]
    public async Task A_restart_after_the_switch_keeps_the_environment_that_is_now_current()
    {
        var store = new ModelLabRuntimeUpdateStore(Path.Combine(_folder, "lab", "runtime-update.json"));
        store.Save(InterruptedCandidate("2026.12.10"));
        FakeLabWsl wsl = WithLinks(current: "2026.12.10", previous: "2026.12.9");
        Rig rig = Build(wsl, store: store);

        await rig.Service.Recovery;

        Assert.DoesNotContain(Envs + "/2026.12.10", wsl.DeletedDirectories);
        Assert.Contains(LabHome + "/jobs/update-" + InterruptedCandidate("2026.12.10").Id, wsl.DeletedDirectories);
    }

    [Fact]
    public async Task Rollback_swaps_the_links_and_both_environments_stay()
    {
        FakeLabWsl wsl = WithLinks(current: "2026.12.10", previous: "2026.12.9");
        Rig rig = Build(wsl);

        string version = await rig.Service.RollbackAsync(CancellationToken.None);

        Assert.Equal("2026.12.9", version);
        Assert.Equal(new[]
        {
            $"rm -f -- {Previous}.next",
            $"ln -s -- 2026.12.10 {Previous}.next",
            $"mv -T -- {Previous}.next {Previous}",
            $"rm -f -- {Current}.next",
            $"ln -s -- 2026.12.9 {Current}.next",
            $"mv -T -- {Current}.next {Current}",
        }, Moves(wsl));
        Assert.Empty(wsl.DeletedDirectories);
        Assert.Single(rig.Changes);
    }

    [Fact]
    public async Task Rollback_is_refused_while_a_lab_job_runs()
    {
        FakeLabWsl wsl = WithLinks(current: "2026.12.10", previous: "2026.12.9");
        Rig rig = Build(wsl);
        using LabJobLease training = rig.Gate.TryAcquire(ModelLabTrainingService.JobKind)!;

        ModelLabException refused = await Assert.ThrowsAsync<ModelLabException>(() => rig.Service.RollbackAsync(CancellationToken.None));

        Assert.Equal(ModelLabFailure.Conflict, refused.Failure);
        Assert.Contains("training job", refused.Message);
        Assert.Empty(Moves(wsl));
    }

    [Fact]
    public async Task Rollback_is_refused_when_there_is_no_earlier_environment_or_its_python_cannot_run()
    {
        Rig none = Build(WithLinks(current: "2026.12.10", previous: null));
        ModelLabException noPrevious = await Assert.ThrowsAsync<ModelLabException>(() => none.Service.RollbackAsync(CancellationToken.None));
        Assert.Equal(ModelLabFailure.Conflict, noPrevious.Failure);

        FakeLabWsl broken = WithLinks(current: "2026.12.10", previous: "2026.12.9");
        broken.PythonReady = false;
        Rig brokenRig = Build(broken);
        ModelLabException cannotRun = await Assert.ThrowsAsync<ModelLabException>(() => brokenRig.Service.RollbackAsync(CancellationToken.None));
        Assert.Equal(ModelLabFailure.Conflict, cannotRun.Failure);
        Assert.Empty(Moves(broken));
    }

    [Fact]
    public async Task The_first_update_from_the_legacy_venv_keeps_the_venv_as_previous_so_a_rollback_returns_to_it()
    {
        FakeLabWsl wsl = WithLinks(current: null, previous: null);
        Rig rig = Build(wsl);

        await rig.Service.StartAsync(new RuntimeUpdateRequest("2026.12.10", "2026.12.8"), CancellationToken.None);
        RuntimeUpdateView done = await WaitForEndAsync(rig.Service);

        Assert.Equal(ModelLabTrainingStatus.Done, done.Status);
        Assert.Equal($"ln -s -- ../venv {Previous}.next", Moves(wsl)[1]);
        Assert.Equal($"ln -s -- 2026.12.10 {Current}.next", Moves(wsl)[4]);
        Assert.DoesNotContain(LabHome + "/venv", wsl.DeletedDirectories);
        Assert.DoesNotContain(wsl.DeletedDirectories, folder => folder.EndsWith("/venv", StringComparison.Ordinal));

        // The rollback now points the current link back at the legacy venv, and the new environment becomes the earlier one.
        WithLinksAnswer(wsl, current: "2026.12.10", previous: "../venv");
        string version = await rig.Service.RollbackAsync(CancellationToken.None);
        Assert.Equal("venv", version);
        Assert.Equal($"ln -s -- ../venv {Current}.next", Moves(wsl)[^2]);
    }

    [Fact]
    public async Task A_version_that_is_not_a_release_number_is_refused_before_anything_runs()
    {
        var wsl = new FakeLabWsl();
        Rig rig = Build(wsl);

        ModelLabException refused = await Assert.ThrowsAsync<ModelLabException>(() =>
            rig.Service.StartAsync(new RuntimeUpdateRequest("2026.12.9; touch /tmp/x", "2026.12.8"), CancellationToken.None));

        Assert.Equal(ModelLabFailure.Invalid, refused.Failure);
        Assert.Empty(wsl.Commands);
        Assert.Empty(rig.Launcher.Started);
    }

    [Theory]
    [InlineData("")]
    [InlineData("latest")]
    [InlineData("2026.12.10rc1")]
    [InlineData("../x")]
    [InlineData("2026.12.10 ")]
    public async Task Each_version_must_be_a_plain_release_number(string version)
    {
        var wsl = new FakeLabWsl();
        Rig rig = Build(wsl);

        ModelLabException refused = await Assert.ThrowsAsync<ModelLabException>(() =>
            rig.Service.StartAsync(new RuntimeUpdateRequest(version, "2026.12.8"), CancellationToken.None));

        Assert.Equal(ModelLabFailure.Invalid, refused.Failure);
        Assert.Empty(rig.Launcher.Started);
    }

    [Fact]
    public async Task An_update_to_the_version_in_use_or_the_earlier_one_is_refused()
    {
        Rig rig = Build(WithLinks(current: "2026.12.9", previous: "2026.12.8"));

        ModelLabException inUse = await Assert.ThrowsAsync<ModelLabException>(() =>
            rig.Service.StartAsync(new RuntimeUpdateRequest("2026.12.9", "2026.12.7"), CancellationToken.None));
        ModelLabException earlier = await Assert.ThrowsAsync<ModelLabException>(() =>
            rig.Service.StartAsync(new RuntimeUpdateRequest("2026.12.8", "2026.12.7"), CancellationToken.None));

        Assert.Equal(ModelLabFailure.Conflict, inUse.Failure);
        Assert.Equal(ModelLabFailure.Conflict, earlier.Failure);
        Assert.Empty(rig.Launcher.Started);
    }

    [Fact]
    public async Task An_update_waits_while_a_plan_runs_or_another_lab_job_holds_the_gate()
    {
        Rig plan = Build(WithLinks(current: "2026.12.9", previous: null), planBusy: () => true);
        ModelLabException planRefusal = await Assert.ThrowsAsync<ModelLabException>(() =>
            plan.Service.StartAsync(new RuntimeUpdateRequest("2026.12.10", "2026.12.8"), CancellationToken.None));
        Assert.Equal(ModelLabFailure.Conflict, planRefusal.Failure);
        Assert.Null(plan.Gate.HeldBy);

        Rig training = Build(WithLinks(current: "2026.12.9", previous: null));
        using LabJobLease lease = training.Gate.TryAcquire(ModelLabTrainingService.JobKind)!;
        ModelLabException jobRefusal = await Assert.ThrowsAsync<ModelLabException>(() =>
            training.Service.StartAsync(new RuntimeUpdateRequest("2026.12.10", "2026.12.8"), CancellationToken.None));
        Assert.Equal(ModelLabFailure.Conflict, jobRefusal.Failure);
        Assert.Empty(training.Launcher.Started);
    }

    [Fact]
    public async Task Check_reports_the_installed_versions_and_the_newest_releases_and_asks_PyPI_only_when_called()
    {
        var pypi = new FakePyPi
        {
            Pages =
            {
                ["unsloth/json"] = FakePyPi.Releases(("2026.12.9", false), ("2026.12.10", false)),
                ["unsloth/2026.12.10/json"] = FakePyPi.Requirements("unsloth_zoo>=2026.12.7"),
                ["unsloth_zoo/json"] = FakePyPi.Releases(("2026.12.7", false), ("2026.12.8", false)),
            },
        };
        Rig rig = Build(WithLinks(current: "2026.12.9", previous: null), pypi: pypi);
        Assert.Empty(pypi.Requests);

        RuntimeCheckView check = await rig.Service.CheckAsync(CancellationToken.None);

        Assert.Equal("2026.12.9", check.Installed.UnslothVersion);
        Assert.Equal("2026.12.7", check.Installed.UnslothZooVersion);
        Assert.Equal(new RuntimeReleases("2026.12.10", "2026.12.8"), check.Available);
        Assert.True(check.UpdateAvailable);
    }

    [Fact]
    public async Task Check_says_no_update_when_the_installed_versions_are_the_newest()
    {
        var pypi = new FakePyPi
        {
            Pages =
            {
                ["unsloth/json"] = FakePyPi.Releases(("2026.12.9", false)),
                ["unsloth/2026.12.9/json"] = FakePyPi.Requirements("unsloth_zoo>=2026.12.7"),
                ["unsloth_zoo/json"] = FakePyPi.Releases(("2026.12.7", false)),
            },
        };
        Rig rig = Build(WithLinks(current: "2026.12.9", previous: null), pypi: pypi);

        RuntimeCheckView check = await rig.Service.CheckAsync(CancellationToken.None);

        Assert.False(check.UpdateAvailable);
    }

    [Fact]
    public async Task Check_says_so_clearly_when_PyPI_cannot_be_reached()
    {
        Rig rig = Build(WithLinks(current: "2026.12.9", previous: null), pypi: new FakePyPi { Offline = true });

        ModelLabException failure = await Assert.ThrowsAsync<ModelLabException>(() => rig.Service.CheckAsync(CancellationToken.None));

        Assert.Equal(ModelLabFailure.Upstream, failure.Failure);
        Assert.Contains("Could not reach PyPI", failure.Message);
    }

    private static RuntimeUpdateJob InterruptedCandidate(string version) => new()
    {
        Id = "0123456789abcdef0123456789abcdef",
        Status = ModelLabTrainingStatus.Running,
        Stage = ModelLabRuntimeUpdateStages.Testing,
        UnslothVersion = version,
        UnslothZooVersion = "2026.12.8",
        LlamaCppTag = "b13258",
        CreatedUtc = new DateTimeOffset(2026, 12, 16, 9, 0, 0, TimeSpan.Zero),
        Distro = ModelLabTrainingPaths.DefaultDistro,
        Home = FakeLabWsl.Home,
        JobDir = LabHome + "/jobs/update-0123456789abcdef0123456789abcdef",
    };

    // Answers the link reads of an existing fake, for a second step in one test.
    private static void WithLinksAnswer(FakeLabWsl wsl, string current, string previous)
    {
        wsl.Answer = arguments => arguments[0] switch
        {
            "readlink" when arguments[1] == Current => new LabWslResult(0, current + "\n"),
            "readlink" when arguments[1] == Previous => new LabWslResult(0, previous + "\n"),
            _ => null,
        };
    }

    [Fact]
    public async Task Stop_during_the_test_run_keeps_the_card_until_the_runner_inside_WSL_has_ended()
    {
        FakeLabWsl wsl = WithLinks(current: "2026.12.9", previous: null);
        Func<IReadOnlyList<string>, LabWslResult?> links = wsl.Answer!;
        bool ended = false;
        int looks = 0;
        wsl.Answer = arguments =>
        {
            if (arguments[0] != "cat") return links(arguments);
            Interlocked.Increment(ref looks);
            return new LabWslResult(Volatile.Read(ref ended) ? 1 : 0, "python\0/mnt/c/train.py\0");
        };
        Rig rig = Build(wsl, onStart: (info, process) =>
        {
            if (IsSetup(info))
            {
                process.Finish(0);
                return;
            }

            string[] arguments = [.. info.ArgumentList];
            string jobFile = arguments[^1];
            wsl.WriteAllText(string.Empty, jobFile[..jobFile.LastIndexOf('/')] + "/runner.pid", "4242\n");
        });

        await rig.Service.StartAsync(new RuntimeUpdateRequest("2026.12.10", "2026.12.8"), CancellationToken.None);
        await WaitForStartsAsync(rig.Launcher, 2);
        await rig.Service.StopAsync(CancellationToken.None);
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref looks) > 2, TimeSpan.FromSeconds(10)));
        Assert.Equal(["taken"], rig.CardEvents);

        Volatile.Write(ref ended, true);
        Assert.Equal(ModelLabTrainingStatus.Stopped, (await WaitForEndAsync(rig.Service)).Status);
        Assert.Equal(["taken", "given back"], rig.CardEvents);
    }

    [Fact]
    public async Task A_restart_during_the_test_run_ends_its_runner_before_anything_else_gets_the_card()
    {
        RuntimeUpdateJob lost = InterruptedCandidate("2026.12.10") with { RunnerMayRun = true, CreatedUtc = DateTimeOffset.UtcNow };
        var store = new ModelLabRuntimeUpdateStore(Path.Combine(_folder, "lab", "runtime-update.json"));
        store.Save(lost);
        FakeLabWsl wsl = WithLinks(current: "2026.12.9", previous: null);
        wsl.WriteAllText(string.Empty, lost.JobDir + "/runner.pid", "4242\n");
        Func<IReadOnlyList<string>, LabWslResult?> links = wsl.Answer!;
        bool ended = false;
        wsl.Answer = arguments =>
        {
            ended |= arguments[0] == "kill";
            return arguments[0] == "cat" ? new LabWslResult(ended ? 1 : 0, "python\0/mnt/c/train.py\0") : links(arguments);
        };

        Rig rig = Build(wsl, store: store);
        await rig.Service.Recovery;

        Assert.Equal(["blocked", "given back"], rig.CardEvents);
        Assert.Contains(wsl.Commands, command => command.SequenceEqual(["kill", "-TERM", "4242"]));
        Assert.False(store.Latest!.RunnerMayRun);
    }

    [Fact]
    public async Task While_WSL_does_not_say_whether_a_lost_test_run_has_ended_the_card_stays_held_and_nothing_waits_for_it_in_vain()
    {
        RuntimeUpdateJob lost = InterruptedCandidate("2026.12.10") with { RunnerMayRun = true, CreatedUtc = DateTimeOffset.UtcNow };
        var store = new ModelLabRuntimeUpdateStore(Path.Combine(_folder, "lab", "runtime-update.json"));
        store.Save(lost);
        FakeLabWsl wsl = WithLinks(current: "2026.12.9", previous: null);
        Func<IReadOnlyList<string>, LabWslResult?> links = wsl.Answer!;
        bool answers = false;
        wsl.Answer = arguments => Volatile.Read(ref answers) ? links(arguments) : new LabWslResult(-1, string.Empty);

        Rig rig = Build(wsl, store: store);
        ModelLabException refused = await Assert.ThrowsAsync<ModelLabException>(() => rig.Service.RollbackAsync(CancellationToken.None));

        Assert.Equal((ModelLabFailure.Conflict, ModelLabRunnerEnd.NoAnswer), (refused.Failure, refused.Message));
        Assert.Equal(ModelLabRunnerEnd.NoAnswer, rig.Service.Latest()!.Error);
        Assert.Equal(["blocked"], rig.CardEvents);

        Volatile.Write(ref answers, true);
        await rig.Service.Recovery;
        Assert.Equal(["blocked", "given back"], rig.CardEvents);
        Assert.NotEqual(ModelLabRunnerEnd.NoAnswer, rig.Service.Latest()!.Error);
    }
}
