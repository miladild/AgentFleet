using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace AgentFleet;

/// <summary>The steps of an update: the setup, the test run, the switch of the links, and the cleanup of a failed one.</summary>
internal sealed partial class ModelLabRuntimeUpdateService
{
    // The last lines of a failed step's output kept on the record, enough to see why the step ended.
    private const int FailureTailLines = 20;

    /// <summary>How one step (or the whole update) ended: done (or the step passed), stopped, or failed with a message and output tail.</summary>
    private sealed record RunOutcome(string Status, string? Error, IReadOnlyList<string> Tail)
    {
        /// <summary>True when the update may go on (for a step) or is done (for the whole update).</summary>
        public bool Succeeded => Status == ModelLabTrainingStatus.Done;

        public static RunOutcome Ok() => new(ModelLabTrainingStatus.Done, null, []);

        public static RunOutcome Stopped() => new(ModelLabTrainingStatus.Stopped, null, []);

        public static RunOutcome Failed(string error, IReadOnlyList<string> tail) => new(ModelLabTrainingStatus.Failed, error, tail);
    }

    // Runs the update in the background and records how it ended. The gate and the live state are released before the record is saved,
    // so a caller that sees the final record also sees the gate free. It never throws: a failure is recorded on the update.
    private async Task RunAsync(LiveUpdate live, LabJobLease lease)
    {
        RunOutcome outcome;
        try
        {
            outcome = await ExecuteAsync(live);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            outcome = RunOutcome.Failed($"The update could not finish. {exception.Message}", []);
        }

        if (!outcome.Succeeded)
        {
            await DiscardNewEnvironmentAsync(live.Job);
        }

        RemoveJobFolder(live.Job);

        RuntimeUpdateJob final = live.Job with
        {
            Status = outcome.Status,
            Stage = outcome.Succeeded ? ModelLabRuntimeUpdateStages.Done : live.Job.Stage,
            Error = outcome.Error,
            FailureTail = outcome.Tail,
            FinishedUtc = _clock.GetUtcNow(),
            RunnerMayRun = false,
        };
        lock (_lock)
        {
            _live = null;
        }

        lease.Dispose();
        _store.Save(final);
        if (outcome.Succeeded)
        {
            _environmentChanged();
        }
    }

    private async Task<RunOutcome> ExecuteAsync(LiveUpdate live)
    {
        RunOutcome install = await InstallAsync(live);
        if (!install.Succeeded) return install;

        Advance(live, ModelLabRuntimeUpdateStages.Testing);
        RunOutcome test = await TestAsync(live);
        if (!test.Succeeded) return test;

        if (live.StopRequested) return RunOutcome.Stopped();
        Advance(live, ModelLabRuntimeUpdateStages.Switching);
        await SwitchAsync(live.Job);
        return RunOutcome.Ok();
    }

    private void Advance(LiveUpdate live, string stage)
    {
        live.Job = live.Job with { Stage = stage };
        _store.Save(live.Job);
    }

    // Builds the new environment with the shipped setup script, with the versions of this update and the llama.cpp tag it keeps.
    private async Task<RunOutcome> InstallAsync(LiveUpdate live)
    {
        RuntimeUpdateJob job = live.Job;
        string envDir = EnvDirOf(job);
        string setupWsl = ModelLabTrainingPaths.WslPathOf(Path.Combine(live.TrainerFolder, SetupScript));
        string pidPath = Join(job.JobDir, SetupPidFile);

        // A folder from an earlier try is not in use: StartAsync refused the versions that are.
        _files.DeleteDirectory(job.Distro, envDir);
        _files.CreateDirectory(job.Distro, job.JobDir);
        ILabProcess process = _launcher.Start(SetupStartInfo(job, setupWsl, envDir, pidPath));
        live.Process = process;
        live.PidPath = pidPath;
        if (live.StopRequested)
        {
            process.KillTree();
        }

        int code = await process.Exited;
        live.Process = null;
        live.PidPath = null;
        if (live.StopRequested) return RunOutcome.Stopped();
        if (code != 0)
        {
            return RunOutcome.Failed($"Building the new environment failed with exit code {code}.", Tail(process));
        }

        return RunOutcome.Ok();
    }

    // Runs the shipped runner on a generated dataset, the same way a training job does, and checks what it reports.
    private async Task<RunOutcome> TestAsync(LiveUpdate live)
    {
        if (live.StopRequested) return RunOutcome.Stopped();
        RuntimeUpdateJob job = live.Job;
        string datasetPath = Join(job.JobDir, DatasetFile);
        string jobFile = Join(job.JobDir, JobFile);
        string python = Join(EnvDirOf(job), "bin", "python");
        string runnerWsl = ModelLabTrainingPaths.WslPathOf(Path.Combine(live.TrainerFolder, ModelLabTrainerFiles.TrainerFile));

        _files.CreateDirectory(job.Distro, job.JobDir);
        _files.WriteAllText(job.Distro, datasetPath, ModelLabRuntimeSmoke.Dataset());
        _files.WriteAllText(job.Distro, jobFile, JsonSerializer.Serialize(ModelLabRuntimeSmoke.JobFor(job.JobDir, datasetPath), JsonOptions));
        try
        {
            // The test needs the graphics card to itself, as a training job does: every engine gives its model back first.
            using CardLease card = await TakeCardAsync(live);
            if (live.StopRequested) return RunOutcome.Stopped();
            if (!card.Verdict.Clear)
            {
                return RunOutcome.Failed($"The new environment could not be tested. {card.Verdict.Reason}", []);
            }

            live.Job = live.Job with { RunnerMayRun = true };
            _store.Save(live.Job);
            ILabProcess process = _launcher.Start(RunnerStartInfo(job, python, runnerWsl, jobFile));
            live.Process = process;
            live.PidPath = Join(job.JobDir, ModelLabRunnerEnd.PidFile);
            if (live.StopRequested)
            {
                process.KillTree();
            }

            int code = await process.Exited;
            if (live.StopRequested || code != 0)
            {
                // What ended is wsl.exe. The runner inside may still hold the graphics card, which is given back at the end of this block.
                await _runners.EndAsync(job.Distro, job.JobDir, terminate: !live.StopRequested);
            }

            live.Process = null;
            live.PidPath = null;
            if (live.StopRequested) return RunOutcome.Stopped();

            SmokeReport report = ReadReport(job);
            long? ggufBytes = report.GgufPath is null ? null : await GgufBytesAsync(job.Distro, report.GgufPath);
            string? failure = ModelLabRuntimeSmoke.FailureOf(code, report, ggufBytes);
            return failure is null ? RunOutcome.Ok() : RunOutcome.Failed(failure, Tail(process));
        }
        finally
        {
            // The test's files (the dataset, the job file, the status and the output) are not needed once it has ended.
            RemoveJobFolder(job);
        }
    }

    // An engine that is in the middle of an answer is waited for: giving up would throw away an environment that took long to build.
    private async Task<CardLease> TakeCardAsync(LiveUpdate live)
    {
        long started = _clock.GetTimestamp();
        while (true)
        {
            CardLease card = await _takeCard(CancellationToken.None);
            if (card.Verdict.Clear || live.StopRequested || _clock.GetElapsedTime(started) >= _cardPatience)
            {
                return card;
            }

            card.Dispose();
            await Task.Delay(_pause);
        }
    }

    // Moves the links: the earlier link to the environment in use first, then the current link to the new one. The record of the new
    // environment says which pins it was built from. Any folder beyond the current and the previous one is removed.
    private async Task SwitchAsync(RuntimeUpdateJob job)
    {
        string envs = EnvsOf(job.Home);
        string currentPath = Join(envs, ModelLabRuntimeLinks.CurrentName);
        string previousPath = Join(envs, ModelLabRuntimeLinks.PreviousName);
        string? oldCurrent = await _probe.ReadLinkAsync(job.Distro, currentPath, CancellationToken.None);
        string? oldPrevious = await _probe.ReadLinkAsync(job.Distro, previousPath, CancellationToken.None);

        var record = new Dictionary<string, string>
        {
            ["unsloth"] = job.UnslothVersion,
            ["unsloth_zoo"] = job.UnslothZooVersion,
            ["llama_cpp_tag"] = job.LlamaCppTag,
        };
        _files.WriteAllText(job.Distro, Join(EnvDirOf(job), RecordFile), JsonSerializer.Serialize(record, JsonOptions));

        // Before envs/current existed, the legacy venv was the environment in use: the earlier link names it, so a rollback returns to it.
        string? inUse = oldCurrent ?? (await _probe.IsExecutableAsync(job.Distro, Join(LabHome(job.Home), ModelLabRuntimeProbe.LegacyFolder, "bin", "python"), CancellationToken.None)
            ? ModelLabRuntimeProbe.LegacyLinkTarget
            : null);
        await MoveLinkAsync(previousPath, inUse, CancellationToken.None);
        try
        {
            await _links.ReplaceAsync(currentPath, job.UnslothVersion, CancellationToken.None);
        }
        catch
        {
            // The current link did not move, so the earlier one goes back to what it was.
            try
            {
                await MoveLinkAsync(previousPath, oldPrevious, CancellationToken.None);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // The original failure is what the caller reports.
            }

            throw;
        }

        // The new current link is in place, so a folder that is no longer linked is only cleaned up, never a reason to fail.
        string? dropped = ModelLabRuntimeLinks.NameOf(oldPrevious);
        if (ReleaseVersions.IsPlain(dropped) && dropped != ModelLabRuntimeLinks.NameOf(oldCurrent))
        {
            try
            {
                _files.DeleteDirectory(job.Distro, Join(envs, dropped!));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // A folder that stays is not linked and is not used.
            }
        }
    }

    // A failed or stopped update removes the environment it built, unless the links already point at it.
    private async Task DiscardNewEnvironmentAsync(RuntimeUpdateJob job)
    {
        try
        {
            string? current = ModelLabRuntimeLinks.NameOf(await _probe.ReadLinkAsync(job.Distro, Join(EnvsOf(job.Home), ModelLabRuntimeLinks.CurrentName), CancellationToken.None));
            if (current != job.UnslothVersion)
            {
                _files.DeleteDirectory(job.Distro, EnvDirOf(job));
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException)
        {
            // The folder stays unlinked; the next update that starts removes it before it builds the same version.
        }
    }

    // The job folder holds the setup's pid and the test's files; it goes whatever the outcome. A folder that stays is not linked.
    private void RemoveJobFolder(RuntimeUpdateJob job)
    {
        try
        {
            _files.DeleteDirectory(job.Distro, job.JobDir);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The folder stays; nothing reads it.
        }
    }

    private SmokeReport ReadReport(RuntimeUpdateJob job)
    {
        string path = Join(job.JobDir, StatusFile);
        try
        {
            return _files.FileExists(job.Distro, path) ? SmokeReport.Parse(_files.ReadAllText(job.Distro, path)) : SmokeReport.Empty;
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
            return SmokeReport.Empty;
        }
    }

    private async Task<long?> GgufBytesAsync(string distro, string path)
    {
        LabWslResult result = await _wsl.RunAsync(distro, ["stat", "-c", "%s", path], CancellationToken.None);
        return result.ExitCode == 0 && long.TryParse(result.Output.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out long bytes)
            ? bytes
            : null;
    }

    private static string[] Tail(ILabProcess process) => process.RecentOutput().TakeLast(FailureTailLines).ToArray();

    // The setup script: wsl.exe in the lab home, running the wrapper that records its pid and then runs the script with the arguments.
    private static ProcessStartInfo SetupStartInfo(RuntimeUpdateJob job, string setupWsl, string envDir, string pidPath)
    {
        var startInfo = new ProcessStartInfo(ModelLabTrainingPaths.WslExecutable);
        string[] arguments =
        [
            "-d", job.Distro,
            "--cd", LabHome(job.Home),
            "--exec",
            "bash", "-c", SetupWrapper, pidPath,
            setupWsl,
            "--env", envDir,
            "--unsloth", job.UnslothVersion,
            "--unsloth-zoo", job.UnslothZooVersion,
            "--llama-ref", job.LlamaCppTag,
        ];
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        return startInfo;
    }

    // The test run: wsl.exe in the lab home, running the new environment's Python on the runner with the test job file.
    private static ProcessStartInfo RunnerStartInfo(RuntimeUpdateJob job, string python, string runnerWsl, string jobFile)
    {
        var startInfo = new ProcessStartInfo(ModelLabTrainingPaths.WslExecutable);
        string[] arguments = ["-d", job.Distro, "--cd", LabHome(job.Home), "--exec", python, runnerWsl, "--job", jobFile];
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        return startInfo;
    }
}
