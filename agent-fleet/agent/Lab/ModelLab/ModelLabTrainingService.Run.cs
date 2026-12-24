using System.Diagnostics;
using System.Text.Json;

namespace AgentFleet;

/// <summary>The run loop of a training job: the runner process, its status, and the registration of its GGUF.</summary>
internal sealed partial class ModelLabTrainingService
{
    private const string StatusFile = "status.json";
    private const string PidFile = "runner.pid";
    private const string JobFile = "job.json";
    private const string PythonRelativePath = "venv/bin/python";
    private const string ReadyStage = "done";
    private const string TrainLogFile = "train.log";

    // The last lines of the runner's output kept on a failed job, enough to see why the runner ended.
    private const int FailureTailLines = 20;

    // How often a runner that was told to end is looked at before it is ended for good: half a minute with the usual pause.
    private const int RunnerEndPolls = 15;

    // Learning always steps after this many examples, however many are learned from at once.
    private const int ExamplesForEachStep = 8;

    // The stages of the runner that the job API shows. The runner's failed and stopped states are not stages of the job.
    private static readonly string[] ShownStages = ["starting", "loading", "training", "saving", "exporting", "done"];

    /// <summary>
    /// The outcome of one run: done with the model it registered, failed with a message and the output tail, or stopped.
    /// </summary>
    private sealed record RunResult(string Outcome, string? Error, ModelLabTrainingModel? Model, IReadOnlyList<string>? FailureTail = null, bool BaselineCached = false)
    {
        public bool Succeeded => Outcome == ModelLabTrainingStatus.Done;

        public static RunResult Failed(string message, IReadOnlyList<string> tail) => new(ModelLabTrainingStatus.Failed, message, null, tail);

        public static RunResult Stopped { get; } = new(ModelLabTrainingStatus.Stopped, null, null);
    }

    /// <summary>
    /// Runs the job's runs in order, then records its outcome. The graphics card, the gate and the live state are released before the
    /// outcome is saved, so a caller that sees the final status also sees them free. It never throws: a failure is recorded on the job.
    /// </summary>
    private async Task RunJobAsync(ModelLabTrainingJob job, LiveTraining live, LabJobLease lease, CardLease card)
    {
        ModelLabTrainingJob current = job;
        string status = ModelLabTrainingStatus.Done;
        string? error = null;
        IReadOnlyList<string> failureTail = [];
        try
        {
            string[] kinds = job.IncludeBaseline ? new[] { BaselineKind, TrainedKind } : new[] { TrainedKind };
            foreach ((int index, string kind) in kinds.Index())
            {
                // The log path is saved before the run starts, so a job a restart finds running still says where its log is.
                current = current with
                {
                    LogPath = ModelLabTrainingPaths.Join(RunDirOf(current, kind), TrainLogFile),
                    Run = new ModelLabRunPosition(kind, index + 1, kinds.Length),
                };
                _store.Save(current);

                RunResult result = await RunOneAsync(current, current.Run, live);
                if (result.Model is not null)
                {
                    current = current with { Models = [.. current.Models, result.Model] };
                }

                if (result.BaselineCached)
                {
                    current = current with { BaselineCached = true };
                }

                if (!result.Succeeded)
                {
                    status = result.Outcome;
                    error = result.Error;
                    failureTail = result.FailureTail ?? [];
                    break;
                }
            }
        }
        catch (Exception exception)
        {
            status = ModelLabTrainingStatus.Failed;
            error = $"The job could not finish. {exception.Message}";
            await EndLeftRunnerAsync(current, live);
        }

        ModelLabTrainingJob progress = WithProgress(current, live);
        ModelLabTrainingJob final = progress with
        {
            Status = status,
            // A job that ended done is at its last stage, whatever stage the live state was left at (registering, saving).
            Stage = status == ModelLabTrainingStatus.Done ? ReadyStage : progress.Stage,
            Error = error ?? live.Error,
            FailureTail = failureTail,
            FinishedUtc = _clock.GetUtcNow(),
        };
        _live.TryRemove(job.Id, out _);
        card.Dispose();
        lease.Dispose();
        _store.Save(final);
    }

    private async Task<RunResult> RunOneAsync(ModelLabTrainingJob job, ModelLabRunPosition run, LiveTraining live)
    {
        if (live.StopRequested)
        {
            return RunResult.Stopped;
        }

        string kind = run.Kind;
        bool train = kind == TrainedKind;
        string runDir = RunDirOf(job, kind);
        string jobFile = ModelLabTrainingPaths.Join(runDir, JobFile);
        _files.CreateDirectory(job.Distro, runDir);
        _files.WriteAllText(job.Distro, jobFile, JsonSerializer.Serialize(RunnerJob(job, runDir, train), JsonOptions));
        live.Begin(runDir, run);

        ILabProcess process = _launcher.Start(BuildRunnerStartInfo(job, jobFile));
        live.Process = process;
        if (live.StopRequested)
        {
            process.KillTree();
        }

        while (!process.HasExited)
        {
            ReadStatus(job.Distro, runDir, live);
            await Task.WhenAny(process.Exited, Task.Delay(_pollInterval));
        }

        int code = await process.Exited;
        ReadStatus(job.Distro, runDir, live);
        live.Process = null;
        if (live.StopRequested || code != 0)
        {
            // What ended is wsl.exe. The runner inside may still hold the graphics card, which is given back when this job ends.
            await EndRunnerAsync(job.Distro, runDir, terminate: !live.StopRequested);
        }

        if (live.StopRequested)
        {
            return RunResult.Stopped;
        }

        string? ggufPath = live.GgufPath;
        if (code != 0 || live.Stage != ReadyStage || string.IsNullOrEmpty(ggufPath))
        {
            IReadOnlyList<string> tail = process.RecentOutput().TakeLast(FailureTailLines).ToArray();
            return RunResult.Failed(live.Error ?? $"The runner ended with exit code {code} before it made a GGUF file.", tail);
        }

        live.Stage = "registering";
        string name = ModelNameOf(job.Name, kind);
        ModelLabTrainedModel registered;
        try
        {
            registered = await _registrar.RegisterAsync(
                train ? "trained" : "baseline", name, ModelLabTrainingPaths.UncOf(job.Distro, ggufPath), job.StockModel, live.Cancellation.Token);
        }
        catch (OperationCanceledException) when (live.StopRequested)
        {
            // The registrar removed whatever it had made before it stopped, so a stopped job leaves no model behind.
            return RunResult.Stopped;
        }

        if (live.StopRequested)
        {
            // Stop came as the registration finished: the model is removed again, so the stopped job leaves no model behind.
            await _registrar.DeleteAsync(registered.Name, CancellationToken.None);
            return RunResult.Stopped;
        }

        return new RunResult(ModelLabTrainingStatus.Done, null, new ModelLabTrainingModel(kind, registered.Name, registered.ToolsSupported), null, live.BaselineCached);
    }

    /// <summary>The name a job's model gets in Ollama.</summary>
    private static string ModelNameOf(string jobName, string kind) => kind == TrainedKind ? $"lab-{jobName}" : $"lab-{jobName}-base";

    /// <summary>The folder inside WSL where a run of the job keeps its files: its job file, status, pid and train.log.</summary>
    private static string RunDirOf(ModelLabTrainingJob job, string kind) => ModelLabTrainingPaths.Join(job.JobDir, kind);

    /// <summary>The start info of one runner: wsl.exe in the distro's home, running the Python of the environment on the script.</summary>
    internal ProcessStartInfo BuildRunnerStartInfo(ModelLabTrainingJob job, string jobFile)
    {
        var startInfo = new ProcessStartInfo(ModelLabTrainingPaths.WslExecutable);
        string[] arguments =
        [
            "-d", job.Distro,
            "--cd", ModelLabTrainingPaths.Join(job.Home, ModelLabTrainingPaths.HomeFolder),
            "--exec",
            job.PythonWslPath ?? ModelLabTrainingPaths.Join(job.Home, ModelLabTrainingPaths.HomeFolder, PythonRelativePath),
            job.ScriptWslPath,
            "--job", jobFile,
        ];
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        return startInfo;
    }

    private static object RunnerJob(ModelLabTrainingJob job, string runDir, bool train)
    {
        if (!train)
        {
            // The baseline exports the untrained base, so it needs no dataset and no training settings. Its file is compressed like the
            // trained one, so that the two can be compared.
            return new { jobDir = runDir, baseModel = job.BaseModel, maxSeqLength = job.MaxSeqLength, quantization = job.Compression, train = false };
        }

        return new
        {
            jobDir = runDir,
            baseModel = job.BaseModel,
            datasetPath = job.DatasetWslPath,
            maxSeqLength = job.MaxSeqLength,
            epochs = job.Epochs,
            maxSteps = job.MaxSteps,
            learningRate = job.LearningRate,
            loraR = job.LoraRank,
            loraAlpha = job.LoraRank,
            batchSize = job.BatchSize,
            gradientAccumulation = Math.Max(1, ExamplesForEachStep / job.BatchSize),
            quantization = job.Compression,
            train = true,
        };
    }

    private void ReadStatus(string distro, string runDir, LiveTraining live)
    {
        try
        {
            string path = ModelLabTrainingPaths.Join(runDir, StatusFile);
            if (!_files.FileExists(distro, path)) return;
            using JsonDocument document = JsonDocument.Parse(_files.ReadAllText(distro, path));
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;

            string? stage = StringOf(root, "stage");
            if (stage is not null && ShownStages.Contains(stage, StringComparer.Ordinal)) live.Stage = stage;
            live.Step = IntOf(root, "step") ?? live.Step;
            live.TotalSteps = IntOf(root, "totalSteps") ?? live.TotalSteps;
            live.Loss = DoubleOf(root, "loss") ?? live.Loss;
            live.Error = StringOf(root, "error");
            live.GgufPath = StringOf(root, "ggufPath") ?? live.GgufPath;
            live.BaselineCached = BoolOf(root, "baselineCached") ?? live.BaselineCached;
            live.Versions = VersionsOf(root) ?? live.Versions;
            if (live.Run is { Kind: TrainedKind })
            {
                live.LossHistory = LossHistoryOf(root) ?? live.LossHistory;
                live.RowsDropped = IntOf(root, "rowsDropped") ?? live.RowsDropped;
                live.LossWarning = StringOf(root, "lossWarning") ?? live.LossWarning;
            }
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
            // The runner rewrites status.json atomically, and a read can still lose that race; the next poll reads again.
        }
    }

    /// <summary>
    /// Ends the runners of interrupted jobs that still run train.py, and keeps what each had reported last. Errors are ignored: the
    /// record already says interrupted.
    /// </summary>
    private async Task RecoverRunnersAsync(IReadOnlyList<ModelLabTrainingJob> jobs)
    {
        try
        {
            foreach (ModelLabTrainingJob job in jobs)
            {
                // Read before the runner is told to end: after that its file says stopped instead of where it was.
                KeepLastProgress(job);
                foreach (string kind in new[] { BaselineKind, TrainedKind })
                {
                    await EndRunnerAsync(job.Distro, RunDirOf(job, kind), terminate: true);
                }
            }
        }
        catch (Exception)
        {
            // Nothing else depends on this check; a runner that is still alive shows up in its own log.
        }
    }

    // The progress of a job is saved when it ends, so for a job that was cut off it is still only in the runner's own file.
    private void KeepLastProgress(ModelLabTrainingJob job)
    {
        if (job.Run is not { } run || _store.Find(job.Id) is not { } stored)
        {
            return;
        }

        string runDir = RunDirOf(job, run.Kind);
        if (!_files.FileExists(job.Distro, ModelLabTrainingPaths.Join(runDir, StatusFile)))
        {
            return;
        }

        var last = new LiveTraining();
        last.Begin(runDir, run);
        ReadStatus(job.Distro, runDir, last);
        _store.Save(WithProgress(stored, last));
    }

    /// <summary>
    /// Waits until the runner of a run has ended, for as long as it takes to clear up after itself; one that is still there then is
    /// ended for good. Only a process that runs train.py is touched.
    /// </summary>
    /// <param name="distro">The WSL distro the runner is in.</param>
    /// <param name="runDir">The run's folder, which holds the runner's process id.</param>
    /// <param name="terminate">True to tell the runner to end first; false when it has been told already.</param>
    private async Task EndRunnerAsync(string distro, string runDir, bool terminate)
    {
        string? pid = ReadRunnerPid(distro, runDir);
        if (pid is null)
        {
            // A runner that was cut off right after its start may not have written its process id yet.
            await Task.Delay(_pollInterval);
            pid = ReadRunnerPid(distro, runDir);
        }

        if (pid is null || !await IsRunnerAsync(distro, pid))
        {
            return;
        }

        if (terminate)
        {
            await TerminateAsync(distro, pid, CancellationToken.None);
        }

        for (int poll = 0; poll < RunnerEndPolls; poll++)
        {
            await Task.Delay(_pollInterval);
            if (!await IsRunnerAsync(distro, pid))
            {
                return;
            }
        }

        await SignalAsync(distro, "-KILL", pid, CancellationToken.None);
    }

    // The job broke off while its runner was at work: without the runner's end the card would be given back too early.
    private async Task EndLeftRunnerAsync(ModelLabTrainingJob job, LiveTraining live)
    {
        if (live.Process is not { } process || live.RunDir is not { } runDir)
        {
            return;
        }

        try
        {
            process.KillTree();
            await EndRunnerAsync(job.Distro, runDir, terminate: true);
        }
        catch (Exception)
        {
            // The job has failed already, and its record says why.
        }

        live.Process = null;
    }

    // False also when WSL cannot say: there is nothing left to wait for then.
    private async Task<bool> IsRunnerAsync(string distro, string pid)
    {
        try
        {
            LabWslResult command = await _wsl.RunAsync(distro, ["cat", $"/proc/{pid}/cmdline"], CancellationToken.None);
            return command.ExitCode == 0 && command.Output.Contains("train.py", StringComparison.Ordinal);
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return false;
        }
    }

    // The "lossHistory" list the runner writes. Null when it is missing; an entry without a step or a loss is left out.
    private static IReadOnlyList<ModelLabLossPoint>? LossHistoryOf(JsonElement root)
    {
        if (!root.TryGetProperty("lossHistory", out JsonElement history) || history.ValueKind != JsonValueKind.Array) return null;
        List<ModelLabLossPoint> points = [];
        foreach (JsonElement entry in history.EnumerateArray())
        {
            if (entry.ValueKind == JsonValueKind.Object && IntOf(entry, "step") is { } step && DoubleOf(entry, "loss") is { } loss)
            {
                points.Add(new ModelLabLossPoint(step, loss));
            }
        }

        return points;
    }

    // The "versions" object the runner writes: unsloth, torch and llamaCpp. Null when it is missing or names no version.
    private static ModelLabTrainingVersions? VersionsOf(JsonElement root)
    {
        if (!root.TryGetProperty("versions", out JsonElement versions) || versions.ValueKind != JsonValueKind.Object) return null;
        string? unsloth = StringOf(versions, "unsloth");
        string? torch = StringOf(versions, "torch");
        string? llamaCpp = StringOf(versions, "llamaCpp");
        return unsloth is null && torch is null && llamaCpp is null ? null : new ModelLabTrainingVersions(unsloth, torch, llamaCpp);
    }

    private static bool? BoolOf(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && (value.ValueKind is JsonValueKind.True or JsonValueKind.False) ? value.GetBoolean() : null;

    private static string? StringOf(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int? IntOf(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number) ? number : null;

    private static double? DoubleOf(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double number) ? number : null;
}
