
namespace AgentFleet;

/// <summary>Installs an Ollama update on this computer or over SSH, and waits for the new version to answer.</summary>
internal sealed partial class OllamaUpdateService
{
    // ---- The machine this backend runs on (Windows) ---------------------------------------------------------

    private async Task<string> UpdateThisMachineAsync(Job job, CancellationToken cancellationToken)
    {
        RequireThisMachineCanBeUpdated(job);

        (OllamaReleaseAsset asset, Uri url) = Verified(job.Release, OllamaUpdateAssets.WindowsInstaller);
        DirectoryInfo folder = Directory.CreateTempSubdirectory("agentfleet-ollama-update-");
        try
        {
            string installer = Path.Combine(folder.FullName, OllamaUpdateAssets.WindowsInstaller);
            await DownloadInstallerAsync(job, asset, url, installer, cancellationToken);

            job.Report("Stopping Ollama");
            _host.StopProcesses(["ollama app", "ollama"]);

            string? installerError = await RunWindowsInstallerAsync(job, installer, cancellationToken);
            return await WaitForInstalledVersionAsync(job, installerError, cancellationToken);
        }
        finally
        {
            DeleteQuietly(folder);
        }
    }

    private void RequireThisMachineCanBeUpdated(Job job)
    {
        if (!_host.IsWindows)
        {
            throw new OllamaUpdateException("Updating the machine the fleet runs on is supported on Windows only. Use the manual steps for this machine.");
        }

        if (_host.IsWindowsService)
        {
            throw new OllamaUpdateException("The fleet runs as a Windows service, whose account is not yours, so an installer would put Ollama in the wrong profile. Run the fleet as a scheduled task, or update Ollama by hand.");
        }

        if (!_isThisMachine(job.Root))
        {
            throw new OllamaUpdateException("The update method \"local\" only works for the machine the fleet itself runs on.");
        }
    }

    private async Task DownloadInstallerAsync(Job job, OllamaReleaseAsset asset, Uri url, string installer, CancellationToken cancellationToken)
    {
        job.Report($"Downloading {asset.Name}");
        string actual = await DownloadAsync(url, installer, cancellationToken);
        if (!string.Equals(actual, OllamaUpdateAssets.Hex(asset.Digest!), StringComparison.Ordinal))
        {
            throw new OllamaUpdateException("The downloaded installer's SHA-256 does not match the one GitHub lists for the release, so it was not run. Nothing on this machine was changed.");
        }
    }

    private async Task<string?> RunWindowsInstallerAsync(Job job, string installer, CancellationToken cancellationToken)
    {
        job.Report("Running the installer");
        int exit = await _host.RunInstallerAsync(installer, ["/SILENT", "/NORESTART"], _timings.InstallerLimit, cancellationToken);
        return exit switch
        {
            0 => null,
            -1 => $"The installer did not finish within {_timings.InstallerLimit.TotalMinutes:0} minutes and was ended.",
            _ => $"The installer exited with code {exit}."
        };
    }

    private async Task<string> WaitForInstalledVersionAsync(Job job, string? installerError, CancellationToken cancellationToken)
    {
        job.Report($"Waiting for Ollama to report {job.Release.Version}");
        (string? matched, string? lastSeen) = await WaitForVersionAsync(job.Root, job.Release.Version, installerError is null ? _timings.LocalVersionWait : _timings.ServeGrace * 2, startServe: true, cancellationToken);
        if (installerError is not null)
        {
            throw new OllamaUpdateException($"{installerError} Ollama {(lastSeen is null ? "is not answering" : $"is running version {lastSeen}")}.");
        }

        return matched ?? throw new OllamaUpdateException(
            $"Ollama {(lastSeen is null ? "did not answer" : $"still reports version {lastSeen}")} and not {job.Release.Version}, {_timings.LocalVersionWait.TotalMinutes:0} minutes after the installer finished.");
    }

    // ---- A Linux machine over SSH -----------------------------------------------------------------------------

    private async Task<string> UpdateOverSshAsync(Job job, CancellationToken cancellationToken)
    {
        FleetOllamaUpdateConfig config = job.UpdateConfig ?? throw new OllamaUpdateException("This machine has no SSH update account configured.");
        (OllamaReleaseAsset asset, Uri url) = Verified(job.Release, OllamaUpdateAssets.LinuxAmd64);

        using IRemoteShell shell = await _remote.OpenAsync(config, cancellationToken);
        await RequireUpdateToolsAsync(job, shell, cancellationToken);

        string folder = await ReadWorkFolderAsync(shell, cancellationToken);
        string file = OllamaLinuxUpdate.FilePath(folder);
        string[] script = OllamaLinuxUpdate.Commands(folder, url, OllamaUpdateAssets.Hex(asset.Digest!));
        bool stopped = false;
        try
        {
            await DownloadLinuxUpdateAsync(job, shell, script, asset, cancellationToken);

            stopped = true;
            await ReplaceLinuxOllamaAsync(job, shell, script, cancellationToken);
            stopped = false;

            return await WaitForRemoteVersionAsync(job, cancellationToken);
        }
        catch (Exception exception) when (stopped && exception is OllamaUpdateException or IOException or Renci.SshNet.Common.SshException)
        {
            // Ollama was stopped for the update; leave the machine serving rather than down, and say what went wrong first.
            RemoteResult restart = await TryAsync(shell, script[OllamaLinuxUpdate.Start], cancellationToken);
            throw new OllamaUpdateException(restart.ExitCode == 0
                ? $"{exception.Message} Ollama was started again, but it may not be running the expected version."
                : $"{exception.Message} Starting Ollama again also failed, so it may be stopped: run 'sudo systemctl start ollama' on that machine.");
        }
        finally
        {
            await TryAsync(shell, OllamaLinuxUpdate.Remove(file), CancellationToken.None);
        }
    }

    private async Task RequireUpdateToolsAsync(Job job, IRemoteShell shell, CancellationToken cancellationToken)
    {
        job.Report("Checking the machine");
        await RequireAsync(shell, new RequiredRemoteStep(OllamaLinuxUpdate.CheckSudo, "sudo -n true", "The update account cannot use sudo without a password. Allow it the update commands in sudoers (see the Ollama updates section of the configuration guide)."), cancellationToken);
        await RequireAsync(shell, new RequiredRemoteStep(OllamaLinuxUpdate.CheckCurl, "curl", "curl is not installed on that machine."), cancellationToken);
        await RequireAsync(shell, new RequiredRemoteStep(OllamaLinuxUpdate.CheckZstd, "zstd", "zstd is not installed on that machine (it is in the zstd package)."), cancellationToken);
    }

    private async Task<string> ReadWorkFolderAsync(IRemoteShell shell, CancellationToken cancellationToken)
    {
        RemoteResult home = await shell.RunAsync(OllamaLinuxUpdate.ReadHome, _timings.RemoteStepLimit, cancellationToken);
        if (home.ExitCode != 0 || !OllamaLinuxUpdate.TryWorkFolder(home.Output, out string folder))
        {
            throw new OllamaUpdateException("The update account's home folder could not be read, or its name has characters an update does not accept.");
        }

        return folder;
    }

    private async Task DownloadLinuxUpdateAsync(Job job, IRemoteShell shell, string[] script, OllamaReleaseAsset asset, CancellationToken cancellationToken)
    {
        job.Report("Preparing a download folder");
        await RequireAsync(shell, new RequiredRemoteStep(script[OllamaLinuxUpdate.MakeFolder], "preparing the download folder", null), cancellationToken);
        job.Report($"Downloading {asset.Name}");
        await RequireAsync(shell, new RequiredRemoteStep(script[OllamaLinuxUpdate.Download], "the download", null), cancellationToken, _timings.DownloadLimit);
        job.Report("Verifying the download");
        await RequireAsync(shell, new RequiredRemoteStep(script[OllamaLinuxUpdate.Verify], "the SHA-256 check", "The SHA-256 check of the downloaded file failed: it does not match the one GitHub lists for the release, or sha256sum is not available. Nothing on that machine was changed."), cancellationToken, _timings.InstallerLimit);
    }

    private async Task ReplaceLinuxOllamaAsync(Job job, IRemoteShell shell, string[] script, CancellationToken cancellationToken)
    {
        job.Report("Stopping Ollama");
        await RequireAsync(shell, new RequiredRemoteStep(script[OllamaLinuxUpdate.Stop], "stopping Ollama", null), cancellationToken);
        job.Report("Replacing Ollama's files");
        await RequireAsync(shell, new RequiredRemoteStep(script[OllamaLinuxUpdate.RemoveOld], "removing the old files", null), cancellationToken);
        await RequireAsync(shell, new RequiredRemoteStep(script[OllamaLinuxUpdate.Extract], "unpacking the new files", null), cancellationToken, _timings.InstallerLimit);
        job.Report("Starting Ollama");
        await RequireAsync(shell, new RequiredRemoteStep(script[OllamaLinuxUpdate.Start], "starting Ollama", null), cancellationToken);
    }

    private async Task<string> WaitForRemoteVersionAsync(Job job, CancellationToken cancellationToken)
    {
        job.Report($"Waiting for Ollama to report {job.Release.Version}");
        (string? matched, string? lastSeen) = await WaitForVersionAsync(job.Root, job.Release.Version, _timings.RemoteVersionWait, startServe: false, cancellationToken);
        return matched ?? throw new OllamaUpdateException(
            $"Ollama was started again but {(lastSeen is null ? "does not answer" : $"still reports version {lastSeen}")} and not {job.Release.Version}, {_timings.RemoteVersionWait.TotalMinutes:0} minutes later.");
    }

    private async Task<RemoteResult> TryAsync(IRemoteShell shell, string command, CancellationToken cancellationToken)
    {
        try
        {
            return await shell.RunAsync(command, _timings.RemoteStepLimit, cancellationToken);
        }
        catch (Exception exception) when (exception is IOException or Renci.SshNet.Common.SshException or System.Net.Sockets.SocketException or InvalidOperationException or OperationCanceledException)
        {
            return new RemoteResult(-1, string.Empty, exception.Message);
        }
    }

    private async Task RequireAsync(IRemoteShell shell, RequiredRemoteStep step, CancellationToken cancellationToken, TimeSpan? limit = null)
    {
        (string command, string what, string? explanation) = step;
        RemoteResult result = await shell.RunAsync(command, limit ?? _timings.RemoteStepLimit, cancellationToken);
        if (result.ExitCode == 0)
        {
            return;
        }

        string detail = FirstLine(result.Error.Length > 0 ? result.Error : result.Output);
        throw new OllamaUpdateException(explanation is not null
            ? $"{explanation}{(detail.Length > 0 ? $" ({detail})" : string.Empty)}"
            : $"Failed at {what} (exit {result.ExitCode}){(detail.Length > 0 ? $": {detail}" : ".")}");
    }

    // ---- Shared steps -----------------------------------------------------------------------------------------

    private static (OllamaReleaseAsset Asset, Uri Url) Verified(OllamaRelease release, string assetName)
    {
        if (!OllamaUpdateAssets.TryDownloadUrl(release.Version, assetName, out Uri url))
        {
            throw new OllamaUpdateException("The release's version or file name is not one an update accepts, so nothing was downloaded.");
        }

        OllamaReleaseAsset? asset = release.Asset(assetName);
        if (asset is null)
        {
            throw new OllamaUpdateException($"The release does not list {assetName}, so there is nothing to install for this machine.");
        }

        if (asset.Digest is null)
        {
            throw new OllamaUpdateException($"GitHub lists no SHA-256 for {assetName}, so it cannot be verified and was not downloaded.");
        }

        return (asset, url);
    }

    /// <summary>Polls the machine's version until it is <paramref name="target"/> or <paramref name="total"/> passes. Matched is the version once it is the target; LastSeen is the last version that answered, if any.</summary>
    private async Task<(string? Matched, string? LastSeen)> WaitForVersionAsync(Uri root, string target, TimeSpan total, bool startServe, CancellationToken cancellationToken)
    {
        long started = _clock.GetTimestamp();
        bool serveStarted = false;
        string? lastSeen = null;
        OllamaVersion.TryParse(target, out OllamaVersion wanted);
        while (true)
        {
            string? version = await _probe.GetVersionAsync(root, cancellationToken);
            TimeSpan elapsed = _clock.GetElapsedTime(started);
            if (version is not null)
            {
                lastSeen = version;
                if (OllamaVersion.TryParse(version, out OllamaVersion current) && current.CompareTo(wanted) == 0)
                {
                    return (version, version);
                }
            }
            else if (startServe && !serveStarted && elapsed >= _timings.ServeGrace && _host.OllamaExecutable() is { } executable)
            {
                // The installer relaunches Ollama's app, which starts the server. When nothing answers after a grace
                // period, start the server directly rather than leave the machine without one.
                serveStarted = true;
                _host.StartServeHidden(executable);
            }

            if (elapsed >= total)
            {
                return (null, lastSeen);
            }

            await Task.Delay(_timings.VersionPoll, _clock, cancellationToken);
        }
    }
}
