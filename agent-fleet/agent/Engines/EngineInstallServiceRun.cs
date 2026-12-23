namespace AgentFleet;

/// <summary>Runs one install or uninstall from start to end.</summary>
internal sealed partial class EngineInstallService
{
    private async Task RunAsync(EngineJob job, EngineMachine machine)
    {
        CancellationToken cancelled = job.Cancellation.Token;
        (JobState State, string Message) end;
        try
        {
            using IEngineShell shell = await OpenAsync(machine, cancelled);
            string platform = PlatformOf(machine)!;
            // The page may show an older look, so the machine is checked again before anything changes.
            EngineFacts facts = await ReadFactsAsync(shell, platform, cancelled);
            EnsurePossible(new EngineMachineLook(machine, platform, facts, null, await RunningEnginesAsync(machine, cancelled), null), job.Engine, job.Action);
            EngineScripts scripts = EngineScripts.For(platform == "windows");
            string label = NodeApi.LabelOf(job.Engine);
            if (job.Action == EngineAction.Uninstall)
            {
                Enter(job, "Removing");
                await RunScriptAsync(shell, scripts.Uninstall(job.Engine), EngineScripts.Long, cancelled);
                end = (JobState.Done, $"{label} was removed. Models and settings were kept.");
            }
            else
            {
                EnginePackage package = EngineCatalogue.PackageFor(job.Engine, platform == "windows", facts.Gpu)!;
                await InstallAsync(job, package, shell, scripts, cancelled);
                end = (JobState.Done, $"{label} {package.Version} is installed. The fleet did not start it.");
            }
        }
        catch (OperationCanceledException) when (cancelled.IsCancellationRequested)
        {
            end = (JobState.Cancelled, "Stopped on request.");
        }
        catch (EngineInstallException exception)
        {
            end = (JobState.Failed, exception.Message);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Engine {Action} of {Engine} on {Machine} hit an unexpected problem.", job.Action, job.Engine, job.Machine);
            end = (JobState.Failed, "The job failed unexpectedly. The backend's log has the reason.");
        }

        logger.LogInformation("Engine {Action} of {Engine} on {Machine} ended as {State}: {Message}", job.Action, job.Engine, job.Machine, end.State.ToWire(), end.Message);
        // Released first, so whoever sees the job ended can start the next one.
        Release();
        job.Finish(end.State, end.Message, _clock.GetUtcNow());
        Finished?.Invoke();
    }

    private async Task InstallAsync(EngineJob job, EnginePackage package, IEngineShell shell, EngineScripts scripts, CancellationToken cancelled)
    {
        // Every file is here and checked before the machine is touched.
        DirectoryInfo downloads = Directory.CreateTempSubdirectory("agent-fleet-engine-");
        bool prepared = false;
        try
        {
            Enter(job, "Downloading", package.TotalBytes);
            var files = new List<string>();
            long before = 0;
            foreach (EngineFile file in package.Files)
            {
                long start = before;
                files.Add(await seams.Download(file, downloads.FullName, bytes => job.Report(start + bytes), cancelled));
                before += file.Bytes;
            }

            await RunScriptAsync(shell, scripts.Prepare(job.Engine), EngineScripts.Short, cancelled);
            prepared = true;
            Enter(job, "Copying to the machine", package.TotalBytes);
            before = 0;
            for (int index = 0; index < files.Count; index++)
            {
                long start = before;
                await shell.SendAsync(files[index], scripts.DownloadFolder(job.Engine), bytes => job.Report(start + bytes), cancelled);
                before += package.Files[index].Bytes;
            }

            IReadOnlyList<EngineStep> steps = scripts.Install(package);
            foreach (EngineStep step in steps)
            {
                cancelled.ThrowIfCancellationRequested();
                Enter(job, step.Stage);
                // The last step puts the install in place and records it: stopping it halfway would leave files without a record.
                await RunScriptAsync(shell, step.Script, step.Limit, step == steps[^1] ? CancellationToken.None : cancelled);
            }
        }
        catch when (prepared)
        {
            await ClearAsync(job, shell, scripts);
            throw;
        }
        finally
        {
            DeleteDownloads(downloads);
        }
    }

    private async Task ClearAsync(EngineJob job, IEngineShell shell, EngineScripts scripts)
    {
        Enter(job, "Removing what was copied");
        try
        {
            await RunScriptAsync(shell, scripts.ClearUnfinished(job.Engine), EngineScripts.Long, CancellationToken.None);
        }
        catch (Exception exception)
        {
            // The record still says the install is unfinished, so the next install clears it.
            logger.LogWarning("What the stopped install of {Engine} left on {Machine} could not be removed: {Reason}", job.Engine, job.Machine, exception.Message);
        }
    }

    private void DeleteDownloads(DirectoryInfo folder)
    {
        try
        {
            folder.Delete(recursive: true);
        }
        catch (Exception exception) when (FileErrors.IsExpected(exception))
        {
            logger.LogWarning("The download folder of an engine install could not be removed: {Reason}", exception.Message);
        }
    }

    private void Enter(EngineJob job, string stage, long? totalBytes = null)
    {
        job.Enter(stage, totalBytes);
        logger.LogInformation("Engine {Action} of {Engine} on {Machine}: {Stage}.", job.Action, job.Engine, job.Machine, stage);
    }

    private static async Task RunScriptAsync(IEngineShell shell, string script, TimeSpan limit, CancellationToken cancellationToken)
    {
        RemoteResult result = await shell.RunAsync(script, limit, cancellationToken);
        if (result.ExitCode != 0)
        {
            throw new EngineInstallException($"The machine reported a problem: {LastLine(result)}");
        }
    }
}
