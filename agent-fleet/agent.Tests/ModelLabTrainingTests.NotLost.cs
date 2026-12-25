using System.Net;

namespace AgentFleet.Tests;

// A run does not need Ollama until its model is finished, and a finished model is never lost.
public sealed partial class ModelLabTrainingTests
{
    private const string OldJobDir = "/home/tester/fleet-modellab/jobs/abc";
    private const string OldPidFile = OldJobDir + "/trained/runner.pid";
    private const string NoOllamaAnswer = "The model could not be registered in Ollama.";

    private string StorePath => Path.Combine(_folder, "lab", "training.json");

    // A finished job whose models Ollama did not take, with its files where the runner left them.
    private async Task<(Rig Rig, string Id)> NotAddedAsync(FakeCardComputer? card = null, FleetNodeDefinition[]? engines = null, Func<bool>? planBusy = null)
    {
        Rig rig = Build(card: card, engines: engines, planBusy: planBusy);
        rig.Registrar.Refuse = true;
        ModelLabTrainingJobView done = await RunAsync(rig, Request());
        rig.Registrar.Refuse = false;
        rig.Registrar.Registered.Clear();
        foreach (string kind in new[] { "baseline", "trained" })
        {
            rig.Wsl.WriteAllText(string.Empty, $"{FakeLabWsl.Home}/fleet-modellab/jobs/{done.Id}/{kind}/gguf/{GgufName}", "gguf");
        }

        return (rig, done.Id);
    }

    private Rig BuildAfterRestart(FakeLabWsl wsl, ModelLabTrainingJob? job = null)
    {
        var store = new ModelLabTrainingStore(StorePath);
        store.Save(job ?? Stored(OldJobDir));
        return Build(store: store, files: wsl);
    }

    [Fact]
    public async Task An_ollama_that_is_off_is_a_note_and_not_a_reason_to_refuse_the_start()
    {
        Rig rig = Build();
        rig.Ollama.Off = true;

        ModelLabReadyCheck check = await CheckAsync(rig, "ollama");
        ModelLabTrainingJobView done = await RunAsync(rig, Request());

        Assert.True(check.Ok);
        Assert.Null(check.Fix);
        Assert.Contains("can be added later", check.Text, StringComparison.Ordinal);
        Assert.Equal(ModelLabTrainingStatus.Done, done.Status);
        Assert.Equal(2, rig.Launcher.Started.Count);
    }

    [Fact]
    public async Task A_model_that_ollama_does_not_take_is_kept_and_the_job_still_ends_done()
    {
        (Rig rig, string id) = await NotAddedAsync();

        ModelLabTrainingJobView kept = Build(store: new ModelLabTrainingStore(StorePath)).Service.Get(id);

        Assert.Equal(2, rig.Launcher.Started.Count);
        Assert.Equal(ModelLabTrainingStatus.Done, kept.Status);
        Assert.Equal("done", kept.Stage);
        Assert.Equal(["lab-tiny-tune-base", "lab-tiny-tune"], kept.NotAdded);
        Assert.Empty(kept.Models);
        Assert.Equal(NoOllamaAnswer, kept.Error);
    }

    [Fact]
    public async Task A_kept_model_is_added_later_and_the_job_has_the_card_and_the_gate_meanwhile()
    {
        var card = new FakeCardComputer();
        (Rig rig, string id) = await NotAddedAsync(card, [FakeCardComputer.Junie(LocalJunie)]);
        card.JunieLoaded = true;
        bool alone = true;
        rig.Registrar.WhileRegistering = () =>
        {
            alone &= !card.JunieLoaded && rig.Guard.LabJobOn(LocalOllama) is not null && rig.Gate.HeldBy == ModelLabTrainingService.JobKind;
            return Task.CompletedTask;
        };

        ModelLabTrainingJobView started = await rig.Service.RegisterAsync(id, CancellationToken.None);
        ModelLabTrainingJobView added = await WaitForEndAsync(rig.Service, id);

        Assert.Equal((ModelLabTrainingStatus.Running, "registering"), (started.Status, started.Stage));
        Assert.Null(started.Error);
        Assert.True(alone);
        Assert.Equal(["lab-tiny-tune-base", "lab-tiny-tune"], added.Models.Select(model => model.Name));
        Assert.Empty(added.NotAdded);
        Assert.Null(added.Error);
        Assert.EndsWith(@"\trained\gguf\" + GgufName, rig.Registrar.Registered[1].GgufPath, StringComparison.Ordinal);
        Assert.Equal(2, rig.Launcher.Started.Count);
        Assert.Null(rig.Gate.HeldBy);
        Assert.True(await CardIsFreeAsync(rig));
        Assert.Equal(ModelLabFailure.Conflict, (await FailureOfAsync(() => rig.Service.RegisterAsync(id, CancellationToken.None))).Failure);
    }

    [Fact]
    public async Task A_model_that_still_cannot_be_added_stays_kept_with_the_newest_reason()
    {
        (Rig rig, string id) = await NotAddedAsync();
        rig.Registrar.WhileRegistering = () => rig.Registrar.Registered.Count == 1
            ? Task.CompletedTask
            : throw new ModelLabException(ModelLabFailure.NotFound, "Pull qwen3:0.6b first.");

        await rig.Service.RegisterAsync(id, CancellationToken.None);
        ModelLabTrainingJobView view = await WaitForEndAsync(rig.Service, id);

        Assert.Equal(["lab-tiny-tune-base"], view.Models.Select(model => model.Name));
        Assert.Equal(["lab-tiny-tune"], view.NotAdded);
        Assert.Equal("Pull qwen3:0.6b first.", view.Error);
    }

    [Fact]
    public async Task Adding_is_refused_while_ollama_is_off_a_plan_or_a_job_runs_or_the_file_is_gone()
    {
        bool plan = false;
        (Rig rig, string id) = await NotAddedAsync(planBusy: () => plan);

        rig.Ollama.Off = true;
        await RefusedAsync("Start Ollama");
        rig.Ollama.Off = false;

        plan = true;
        await RefusedAsync("A plan is running");
        plan = false;

        using (rig.Gate.TryAcquire("comparison"))
        {
            await RefusedAsync("A model comparison is running");
        }

        rig.Wsl.Files.Clear();
        await RefusedAsync("not there any more");
        Assert.Empty(rig.Registrar.Registered);
        Assert.True(await CardIsFreeAsync(rig));

        async Task RefusedAsync(string reason)
        {
            ModelLabException refused = await FailureOfAsync(() => rig.Service.RegisterAsync(id, CancellationToken.None));
            Assert.Equal(ModelLabFailure.Conflict, refused.Failure);
            Assert.Contains(reason, refused.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task While_a_model_is_added_the_job_cannot_be_added_again_or_deleted_and_a_stop_keeps_the_file()
    {
        (Rig rig, string id) = await NotAddedAsync();
        rig.Registrar.Block = true;
        await rig.Service.RegisterAsync(id, CancellationToken.None);
        await WaitUntilAsync(() => rig.Registrar.Registered.Count > 0);

        Assert.Equal(ModelLabFailure.Conflict, (await FailureOfAsync(() => rig.Service.RegisterAsync(id, CancellationToken.None))).Failure);
        Assert.Equal(ModelLabFailure.Conflict, (await FailureOfAsync(() => rig.Service.DeleteAsync(id, CancellationToken.None))).Failure);
        await rig.Service.StopAsync(id, CancellationToken.None);
        ModelLabTrainingJobView stopped = await WaitForEndAsync(rig.Service, id);

        Assert.Equal(ModelLabTrainingStatus.Done, stopped.Status);
        Assert.Equal(["lab-tiny-tune-base", "lab-tiny-tune"], stopped.NotAdded);
        Assert.Single(rig.Registrar.Registered);
        Assert.Null(rig.Gate.HeldBy);
    }

    [Fact]
    public async Task A_model_that_was_finished_when_the_backend_restarted_can_be_added()
    {
        var wsl = new FakeLabWsl();
        wsl.WriteStatus(OldJobDir + "/trained", "done", ggufPath: OldJobDir + "/trained/gguf/" + GgufName);
        wsl.WriteAllText(string.Empty, OldJobDir + "/trained/gguf/" + GgufName, "gguf");
        Rig rig = BuildAfterRestart(wsl, Stored(OldJobDir) with { Run = new ModelLabRunPosition("trained", 1, 1) });
        await rig.Service.Recovery;
        Assert.Equal(["lab-old"], rig.Service.Get("abc").NotAdded);

        await rig.Service.RegisterAsync("abc", CancellationToken.None);
        ModelLabTrainingJobView added = await WaitForEndAsync(rig.Service, "abc");

        Assert.Equal(ModelLabTrainingStatus.Done, added.Status);
        Assert.Equal(["lab-old"], added.Models.Select(model => model.Name));
    }

    [Fact]
    public async Task A_job_whose_end_cannot_be_written_still_ends_and_can_be_deleted()
    {
        // The place of the record is taken by a folder while the runner works, so the last write cannot land.
        Rig rig = Build(wsl => (info, process) =>
        {
            File.Delete(StorePath);
            Directory.CreateDirectory(StorePath);
            Finishing(_ => true)(wsl)(info, process);
        });

        string id = (await rig.Service.StartAsync(Request(includeBaseline: false), CancellationToken.None)).Id;
        await WaitUntilAsync(() => rig.Service.List() is [{ Status: ModelLabTrainingStatus.Done }]);
        Directory.Delete(StorePath);
        await rig.Service.DeleteAsync(id, CancellationToken.None);

        Assert.Empty(rig.Service.List());
        Assert.Empty(new ModelLabTrainingStore(StorePath).List());
    }

    [Fact]
    public async Task An_unreadable_process_id_keeps_the_card_and_the_job_says_what_to_do_until_the_runner_is_gone()
    {
        var wsl = new FakeLabWsl { Answer = RunsUntilKilled() };
        wsl.Files[OldPidFile] = "4242\n";
        wsl.Unreadable.Add(OldPidFile);
        Rig rig = BuildAfterRestart(wsl);

        await WaitUntilAsync(() => rig.Service.Get("abc").HeldReason is not null);
        Assert.Contains("wsl --shutdown", rig.Service.Get("abc").HeldReason, StringComparison.Ordinal);
        Assert.False(await CardIsFreeAsync(rig));
        Assert.Equal(ModelLabFailure.Conflict, (await FailureOfAsync(() => rig.Service.DeleteAsync("abc", CancellationToken.None))).Failure);

        wsl.Unreadable.Clear();
        await rig.Service.Recovery;
        Assert.Contains(wsl.Commands, command => command.SequenceEqual(["kill", "-TERM", "4242"]));
        Assert.Null(rig.Service.Get("abc").HeldReason);
        Assert.True(await CardIsFreeAsync(rig));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_runner_counts_as_running_for_as_long_as_WSL_does_not_answer(bool hasPidFile)
    {
        var wsl = new FakeLabWsl();
        if (hasPidFile) wsl.Files["/run/runner.pid"] = "4242\n";
        int looks = 0;
        int told = 0;
        wsl.Answer = _ => ++looks <= 40 ? new LabWslResult(-1, string.Empty) : new LabWslResult(1, string.Empty);

        await new ModelLabRunnerEnd(wsl, wsl, TimeSpan.FromTicks(1)).EndAsync("Ubuntu", "/run", terminate: true, () => told++);

        Assert.True(looks > 40);
        Assert.Equal(1, told);
        Assert.DoesNotContain(wsl.Commands, command => command[0] == "kill");
    }

    [Fact]
    public async Task A_missing_process_id_file_means_no_runner_once_WSL_has_answered()
    {
        var wsl = new FakeLabWsl();

        await new ModelLabRunnerEnd(wsl, wsl, TimeSpan.FromMilliseconds(1)).EndAsync("Ubuntu", "/run", terminate: true, () => Assert.Fail("WSL did answer."));

        Assert.All(wsl.Commands, command => Assert.Equal(["test", "-e", "/run/runner.pid"], command));
    }

    [Fact]
    public async Task A_runner_from_before_the_computer_was_started_is_gone_also_when_WSL_does_not_answer()
    {
        var wsl = new FakeLabWsl { Answer = _ => new LabWslResult(-1, string.Empty) };
        wsl.Files[OldPidFile] = "4242\n";

        Rig rig = BuildAfterRestart(wsl, Stored(OldJobDir) with { CreatedUtc = DateTimeOffset.UtcNow.AddYears(-5) });
        await rig.Service.Recovery.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(await CardIsFreeAsync(rig));
    }
}
