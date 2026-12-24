using System.Diagnostics;
using System.Text.Json;

namespace AgentFleet.Tests;

// The settings of a job, where its runs are, the loss history and the failures the lab recognises.
public sealed partial class ModelLabTrainingTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static JsonElement JobFile(Rig rig, int run) =>
        JsonDocument.Parse(rig.Wsl.ReadAllText(string.Empty, FakeLabWsl.JobFileOf(rig.Launcher.Started[run]))).RootElement;

    private static async Task<ModelLabTrainingJobView> RunAsync(Rig rig, ModelLabTrainingRequest request)
    {
        ModelLabTrainingJobView started = await rig.Service.StartAsync(request, CancellationToken.None);
        return await WaitForEndAsync(rig.Service, started.Id);
    }

    private static Func<FakeLabWsl, Action<ProcessStartInfo, FakeLabProcess>> FailingWith(string error) => wsl => (info, process) =>
    {
        wsl.WriteStatus(FakeLabWsl.RunDirOf(info), "failed", error: error);
        process.Finish(1);
    };

    [Theory]
    [InlineData(1, 8)]
    [InlineData(2, 4)]
    [InlineData(3, 2)]
    [InlineData(8, 1)]
    public async Task The_chosen_settings_reach_the_runner_and_each_step_still_learns_from_about_eight_examples(int batch, int accumulation)
    {
        Rig rig = Build();

        ModelLabTrainingJobView done = await RunAsync(rig, Request() with { LoraRank = 32, BatchSize = batch, Compression = "q8_0" });

        JsonElement trained = JobFile(rig, 1);
        Assert.Equal(32, trained.GetProperty("loraR").GetInt32());
        Assert.Equal(32, trained.GetProperty("loraAlpha").GetInt32());
        Assert.Equal(batch, trained.GetProperty("batchSize").GetInt32());
        Assert.Equal(accumulation, trained.GetProperty("gradientAccumulation").GetInt32());
        Assert.Equal("q8_0", trained.GetProperty("quantization").GetString());
        Assert.Equal("q8_0", JobFile(rig, 0).GetProperty("quantization").GetString());
        Assert.Equal(new ModelLabTrainingSettings(1, 0, 0.0002, 2048, 32, batch, "q8_0", true), done.Settings);
    }

    [Fact]
    public async Task A_request_without_the_new_settings_runs_as_it_always_did()
    {
        Rig rig = Build();

        ModelLabTrainingJobView done = await RunAsync(rig, Request(includeBaseline: false));

        JsonElement trained = JobFile(rig, 0);
        Assert.Equal(16, trained.GetProperty("loraR").GetInt32());
        Assert.Equal(4, trained.GetProperty("gradientAccumulation").GetInt32());
        Assert.Equal("q4_k_m", trained.GetProperty("quantization").GetString());
        Assert.Equal(new ModelLabTrainingSettings(1, 0, 0.0002, 2048, 16, 2, "q4_k_m", false), done.Settings);
    }

    [Theory]
    [InlineData(12, 2, "q4_k_m", "loraRank must")]
    [InlineData(16, 0, "q4_k_m", "batchSize must")]
    [InlineData(16, 9, "q4_k_m", "batchSize must")]
    [InlineData(16, 2, "f16", "compression must")]
    public async Task Settings_outside_the_choices_are_refused_by_the_start_and_by_the_ready_route(int rank, int batch, string compression, string message)
    {
        Rig rig = Build();
        ModelLabTrainingRequest request = Request() with { LoraRank = rank, BatchSize = batch, Compression = compression };

        foreach (Func<Task> ask in new Func<Task>[] { () => rig.Service.StartAsync(request, CancellationToken.None), () => rig.Service.ReadyAsync(request, CancellationToken.None) })
        {
            ModelLabException failure = await FailureOfAsync(ask);
            Assert.Equal(ModelLabFailure.Invalid, failure.Failure);
            Assert.Contains(message, failure.Message, StringComparison.Ordinal);
        }
    }

    private static Func<FakeLabWsl, Action<ProcessStartInfo, FakeLabProcess>> Reporting(string trainedStatus, bool finish) => wsl => (info, process) =>
    {
        string runDir = FakeLabWsl.RunDirOf(info);
        if (runDir.EndsWith("/baseline", StringComparison.Ordinal))
        {
            wsl.WriteAllText(string.Empty, runDir + "/status.json", """{"stage":"done","ggufPath":"/x/base.gguf","rowsDropped":0,"lossHistory":[]}""");
            process.Finish(0);
            return;
        }

        wsl.WriteAllText(string.Empty, runDir + "/status.json", trainedStatus);
        if (finish) process.Finish(0);
    };

    [Fact]
    public async Task A_job_says_which_run_is_active_and_keeps_the_loss_history_what_was_left_out_and_the_warning_after_a_restart()
    {
        const string status = """{"stage":"training","step":2,"totalSteps":9,"loss":1.5,"lossHistory":[{"step":1,"loss":2.5},{"step":2,"loss":1.5}],"rowsDropped":3,"lossWarning":"full text"}""";
        Rig rig = Build(Reporting(status, finish: false));
        ModelLabTrainingJobView started = await rig.Service.StartAsync(Request(), CancellationToken.None);
        await WaitForStageAsync(rig.Service, started.Id, "training");

        void SaysAll(ModelLabTrainingJobView view)
        {
            Assert.Equal(new ModelLabRunPosition("trained", 2, 2), view.Run);
            Assert.Equal([new ModelLabLossPoint(1, 2.5), new ModelLabLossPoint(2, 1.5)], view.LossHistory!);
            Assert.Equal(3, view.RowsDropped);
            Assert.Equal("full text", view.LossWarning);
            Assert.Equal(2, view.Step);
            Assert.Equal("training", view.Stage);
        }

        await WaitUntilAsync(() => rig.Service.Get(started.Id).LossHistory is { Count: 2 });
        SaysAll(rig.Service.Get(started.Id));

        // The backend ends here without a word, and the next one finds the job and the runner's last status.
        Rig next = Build(store: new ModelLabTrainingStore(Path.Combine(_folder, "lab", "training.json")), files: rig.Wsl);
        await next.Service.Recovery;
        ModelLabTrainingJobView found = next.Service.Get(started.Id);
        Assert.Equal(ModelLabTrainingStatus.Interrupted, found.Status);
        SaysAll(found);

        await rig.Service.StopAsync(started.Id, CancellationToken.None);
        ModelLabTrainingJobView stopped = await WaitForEndAsync(rig.Service, started.Id);
        SaysAll(stopped);
    }

    [Fact]
    public async Task The_new_fields_have_the_names_and_shapes_of_the_contract()
    {
        Rig rig = Build(Reporting("""{"stage":"done","ggufPath":"/x/m.gguf","lossHistory":[{"step":1,"loss":2.5}],"rowsDropped":1}""", finish: true));

        string json = JsonSerializer.Serialize(await RunAsync(rig, Request()), Web);

        Assert.Contains("""
            "run":{"kind":"trained","number":2,"count":2},"lossHistory":[{"step":1,"loss":2.5}],"rowsDropped":1,"lossWarning":null,"settings":{"epochs":1,"maxSteps":0,"learningRate":0.0002,"maxSeqLength":2048,"loraRank":16,"batchSize":2,"compression":"q4_k_m","includeBaseline":true},"suggestion":null
            """, json, StringComparison.Ordinal);
    }

    [Fact]
    public void A_job_saved_before_the_new_fields_reads_with_the_settings_it_ran_with()
    {
        string path = Path.Combine(_folder, "lab", "training.json");
        File.WriteAllText(path, """
            {"jobs":[{"id":"old1","name":"old","baseModel":"unsloth/Qwen3-0.6B","stockModel":"qwen3:0.6b","datasetId":"ds1","status":"failed","stage":"training",
            "error":"Out of GPU memory. Try a smaller batchSize","createdUtc":"2026-12-01T10:00:00+00:00","models":[],"epochs":2,"maxSteps":0,"learningRate":0.0001,
            "maxSeqLength":4096,"distro":"Ubuntu","home":"/home/u","jobDir":"/home/u/j","datasetWslPath":"/mnt/c/d.jsonl","scriptWslPath":"/mnt/c/train.py"}]}
            """);

        ModelLabTrainingJobView old = Build(store: new ModelLabTrainingStore(path)).Service.Get("old1");

        Assert.Equal(new ModelLabTrainingSettings(2, 0, 0.0001, 4096, 16, 2, "q4_k_m", false), old.Settings);
        Assert.Null(old.Run);
        Assert.Null(old.LossHistory);
        Assert.Null(old.RowsDropped);
        Assert.Equal(new ModelLabSettingChanges(MaxSeqLength: 2048), old.Suggestion?.Changes);
    }

    [Theory]
    [InlineData("Out of GPU memory. Try a smaller batchSize", 2048, 4, """{"maxSeqLength":1024}""")]
    [InlineData("CUDA out of memory", 700, 4, """{"maxSeqLength":512}""")]
    [InlineData("CUDA out of memory", 512, 4, """{"batchSize":2}""")]
    [InlineData("CUDA out of memory", 512, 1, "{}")]
    [InlineData("every example is longer than maxSeqLength (2048 tokens); raise maxSeqLength", 2048, 2, """{"maxSeqLength":4096}""")]
    [InlineData("every example is longer than maxSeqLength (8192 tokens); raise maxSeqLength", 8192, 2, "{}")]
    [InlineData("[Errno 28] No space left on device", 2048, 2, "{}")]
    public async Task A_known_failure_suggests_only_the_settings_that_avoid_it(string error, int length, int batch, string changes)
    {
        Rig rig = Build(FailingWith(error));

        ModelLabTrainingJobView failed = await RunAsync(rig, Request(includeBaseline: false, maxSeqLength: length) with { BatchSize = batch });

        Assert.NotNull(failed.Suggestion);
        Assert.Equal(changes, JsonSerializer.Serialize(failed.Suggestion.Changes, Web));
    }

    [Fact]
    public async Task An_untouched_copy_that_does_not_fit_is_suggested_to_be_left_out()
    {
        ModelLabTrainingJobView failed = await RunAsync(Build(FailingWith("Out of GPU memory.")), Request());

        Assert.Equal(ModelLabSuggestion.OutOfMemory, failed.Suggestion?.Code);
        Assert.Equal(new ModelLabSettingChanges(IncludeBaseline: false), failed.Suggestion?.Changes);
        Assert.Equal(new ModelLabRunPosition("baseline", 1, 2), failed.Run);
    }

    [Fact]
    public async Task An_unknown_failure_and_a_job_that_ended_well_have_no_suggestion()
    {
        Assert.Null((await RunAsync(Build(FailingWith("something odd")), Request())).Suggestion);
        Assert.Null((await RunAsync(Build(), Request(name: "good"))).Suggestion);
    }

    private static async Task WaitUntilAsync(Func<bool> happened)
    {
        for (int attempt = 0; attempt < 1000; attempt++)
        {
            if (happened()) return;
            await Task.Delay(10);
        }

        throw new TimeoutException("It did not happen in time.");
    }
}
