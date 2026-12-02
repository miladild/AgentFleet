
namespace AgentFleet;

/// <summary>
/// Runs the queued updates one at a time, and holds the messages shown while a plan or another update is running.
/// </summary>
internal sealed partial class OllamaUpdateService
{
    /// <summary>The refusal given when an update is asked for while a plan is running or approved.</summary>
    internal const string PlanRunningMessage = "A plan is running or approved. Wait until it has finished before updating Ollama: an update restarts it and interrupts model use.";

    /// <summary>The refusal given when an update is asked for while another update is running.</summary>
    internal const string UpdateRunningMessage = "An Ollama update is already running. Wait for it to finish.";

    private async Task RunQueueAsync(IReadOnlyList<Job> jobs)
    {
        try
        {
            foreach (Job job in jobs)
            {
                if (SafePlanRunning())
                {
                    job.Fail("A plan started in the meantime, so this machine was not updated.");
                    Announce(job);
                    continue;
                }

                await RunOneAsync(job);
            }
        }
        finally
        {
            lock (_gate)
            {
                _updating = false;
            }
        }
    }

    private async Task RunOneAsync(Job job)
    {
        job.MarkRunning();
        string machine = $"{string.Join(", ", job.Nodes)} ({job.Root.Host}:{job.Root.Port})";
        _logger.LogInformation("Ollama update started on {Machine}: {From} to {To} by {Method}.", machine, job.FromVersion, job.Release.Version, job.Method);
        try
        {
            string final = job.Method switch
            {
                FleetOllamaUpdateConfig.Local => await UpdateThisMachineAsync(job, CancellationToken.None),
                FleetOllamaUpdateConfig.SshLinux => await UpdateOverSshAsync(job, CancellationToken.None),
                _ => throw new OllamaUpdateException("This machine has no update method.")
            };
            job.Succeed(final);
        }
        catch (OllamaUpdateException exception)
        {
            job.Fail(exception.Message);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or UnauthorizedAccessException or InvalidOperationException
            or OperationCanceledException or System.ComponentModel.Win32Exception or System.Net.Sockets.SocketException or Renci.SshNet.Common.SshException)
        {
            job.Fail($"The update stopped: {exception.Message}");
        }
        catch (Exception exception)
        {
            // Whatever else goes wrong, the job must end as failed: a job left "running" would block every later update.
            _logger.LogError(exception, "The Ollama update on {Machine} stopped unexpectedly.", machine);
            job.Fail($"The update stopped unexpectedly: {exception.Message}");
        }
        finally
        {
            OllamaUpdateStatus final = job.Snapshot();
            _logger.LogInformation("Ollama update on {Machine}: {State}, {From} to {To}, now {Final}{Error}.",
                machine, final.State, final.FromVersion, final.TargetVersion, final.FinalVersion ?? "unknown",
                final.Error is null ? string.Empty : $" ({final.Error})");
            Announce(job);
        }
    }

    private void Announce(Job job)
    {
        try
        {
            Finished?.Invoke(job.Snapshot());
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "A listener of the finished update failed.");
        }
    }

    private bool SafePlanRunning()
    {
        try
        {
            return _planRunning();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // If the plans cannot be read, treat one as running: an update must not interrupt work that cannot be seen.
            return true;
        }
    }
}
