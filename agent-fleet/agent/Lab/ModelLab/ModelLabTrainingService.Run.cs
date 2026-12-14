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

    // The stages of the runner that the job API shows. The runner's failed and stopped states are not stages of the job.
    private static readonly string[] ShownStages = ["starting", "loading", "training", "saving", "exporting", "done"];

    /// <summary>The outcome of one run: done with the model it registered, failed with a message, or stopped.</summary>
    private sealed record RunResult(string Outcome, string? Error, ModelLabTrainingModel? Model)
    {
        public bool Succeeded => Outcome == ModelLabTrainingStatus.Done;

        public static RunResult Failed(string message) => new(ModelLabTrainingStatus.Failed, message, null);

        public static RunResult Stopped { get; } = new(ModelLabTrainingStatus.Stopped, null, null);
    }

    /// <summary>
    /// Runs the job's runs in order, then records its outcome. The gate and the live state are released before the outcome is
    /// saved, so a caller that sees the final status also sees the gate free. It never throws: a failure is recorded on the job.
    /// </summary>
    private async Task RunJobAsync(ModelLabTrainingJob job, LiveTraining live, LabJobLease lease)
    {
        ModelLabTrainingJob current = job;
        string status = ModelLabTrainingStatus.Done;
        string? error = null;
        try
        {
            string[] kinds = job.IncludeBaseline ? new[] { BaselineKind, TrainedKind } : new[] { TrainedKind };
            foreach (string kind in kinds)
            {
                RunResult result = await RunOneAsync(current, kind, live);
                if (result.Model is not null)
                {
                    current = current with { Models = [.. current.Models, result.Model] };
                }

                if (!result.Succeeded)
                {
                    status = result.Outcome;
                    error = result.Error;
                    break;
                }
            }
        }
        catch (Exception exception)
        {
            status = ModelLabTrainingStatus.Failed;
            error = $"The job could not finish. {exception.Message}";
        }

        ModelLabTrainingJob final = current with
        {
            Status = status,
            // A job that ended done is at its last stage, whatever stage the live state was left at (registering, saving).
            Stage = status == ModelLabTrainingStatus.Done ? ReadyStage : live.Stage,
            Step = live.Step,
            TotalSteps = live.TotalSteps,
            Loss = live.Loss,
            Error = error ?? live.Error,
            FinishedUtc = DateTimeOffset.UtcNow,
        };
        _live.TryRemove(job.Id, out _);
        lease.Dispose();
        _store.Save(final);
    }

    private async Task<RunResult> RunOneAsync(ModelLabTrainingJob job, string kind, LiveTraining live)
    {
        if (live.StopRequested)
        {
            return RunResult.Stopped;
        }

        bool train = kind == TrainedKind;
        string runDir = ModelLabTrainingPaths.Join(job.JobDir, kind);
        string jobFile = ModelLabTrainingPaths.Join(runDir, JobFile);
        _files.CreateDirectory(job.Distro, runDir);
        _files.WriteAllText(job.Distro, jobFile, JsonSerializer.Serialize(RunnerJob(job, runDir, train), JsonOptions));
        live.Begin(runDir);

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
        if (live.StopRequested)
        {
            return RunResult.Stopped;
        }

        string? ggufPath = live.GgufPath;
        if (code != 0 || live.Stage != ReadyStage || string.IsNullOrEmpty(ggufPath))
        {
            return RunResult.Failed(live.Error ?? $"The runner ended with exit code {code} before it made a GGUF file.");
        }

        live.Stage = "registering";
        string name = train ? $"lab-{job.Name}" : $"lab-{job.Name}-base";
        ModelLabTrainedModel registered = await _registrar.RegisterAsync(
            train ? "trained" : "baseline", name, ModelLabTrainingPaths.UncOf(job.Distro, ggufPath), job.StockModel, CancellationToken.None);

        return new RunResult(ModelLabTrainingStatus.Done, null, new ModelLabTrainingModel(kind, registered.Name, registered.ToolsSupported));
    }

    /// <summary>The start info of one runner: wsl.exe in the distro's home, running the Python of the environment on the script.</summary>
    internal ProcessStartInfo BuildRunnerStartInfo(ModelLabTrainingJob job, string jobFile)
    {
        var startInfo = new ProcessStartInfo(ModelLabTrainingPaths.WslExecutable);
        string[] arguments =
        [
            "-d", job.Distro,
            "--cd", ModelLabTrainingPaths.Join(job.Home, ModelLabTrainingPaths.HomeFolder),
            "--",
            ModelLabTrainingPaths.Join(job.Home, ModelLabTrainingPaths.HomeFolder, PythonRelativePath),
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
            // The baseline exports the untrained base, so it needs no dataset and no training settings.
            return new { jobDir = runDir, baseModel = job.BaseModel, maxSeqLength = job.MaxSeqLength, train = false };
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
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
            // The runner rewrites status.json atomically, and a read can still lose that race; the next poll reads again.
        }
    }

    /// <summary>Marks the runners of interrupted jobs ended when they still run train.py. Errors are ignored: the record already says interrupted.</summary>
    private async Task RecoverRunnersAsync(IReadOnlyList<ModelLabTrainingJob> jobs, CancellationToken ct)
    {
        try
        {
            foreach (ModelLabTrainingJob job in jobs)
            {
                foreach (string kind in new[] { BaselineKind, TrainedKind })
                {
                    string runDir = ModelLabTrainingPaths.Join(job.JobDir, kind);
                    string? pid = ReadRunnerPid(job.Distro, runDir);
                    if (pid is null) continue;

                    LabWslResult command = await _wsl.RunAsync(job.Distro, ["cat", $"/proc/{pid}/cmdline"], ct);
                    if (command.ExitCode == 0 && command.Output.Contains("train.py", StringComparison.Ordinal))
                    {
                        await TerminateAsync(job.Distro, pid, ct);
                    }
                }
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Nothing else depends on this check; a runner that is still alive shows up in its own log.
        }
    }

    private static string? StringOf(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int? IntOf(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number) ? number : null;

    private static double? DoubleOf(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double number) ? number : null;
}
