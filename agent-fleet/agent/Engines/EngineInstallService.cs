using System.Security.Cryptography;
using System.Text;

namespace AgentFleet;

/// <summary>
/// Finds the inference engines on the fleet's computers, and installs or removes them when the owner asks. Nothing here runs by
/// itself. A request names a machine, an engine and an action, and nothing else: what is downloaded and what runs is fixed in
/// <see cref="EngineCatalogue"/> and <see cref="EngineScripts"/>. An action needs all of these: the machine's config allows it, a
/// one-time confirmation for exactly this action, no plan and no other long job, and a fresh check of the machine. One job runs at a time.
/// </summary>
internal sealed partial class EngineInstallService(Func<FleetConfig> config, EngineInstallSeams seams, ILogger logger)
{
    private static readonly TimeSpan LookLimit = TimeSpan.FromSeconds(25);
    private static readonly TimeSpan LookKept = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ConfirmationLife = TimeSpan.FromMinutes(2);

    // More open confirmations than a person makes; the oldest goes first.
    private const int MaxConfirmations = 20;

    private readonly object _gate = new();
    private readonly JobRegistry<EngineJob> _jobs = new();
    private readonly List<(string Token, DateTimeOffset Expires, string Machine, string Engine, string Action)> _confirmations = [];
    private readonly TimeProvider _clock = seams.Clock ?? TimeProvider.System;
    private readonly Func<Uri, bool> _isThisMachine = seams.IsThisMachine ?? OllamaAddress.IsThisMachine;
    private (FleetConfig Config, DateTimeOffset At, Task<EngineMachineLook[]> Looks)? _lastLook;
    private bool _working;

    /// <summary>Raised when a job has ended, however it ended.</summary>
    public event Action? Finished;

    /// <summary>True from the start of a job until it has ended.</summary>
    public bool IsWorking
    {
        get
        {
            lock (_gate)
            {
                return _working;
            }
        }
    }

    /// <summary>Every computer with its engines. A look at the machines is kept for half a minute.</summary>
    public async Task<EnginesReport> ListAsync(CancellationToken cancellationToken)
    {
        EngineMachineLook[] looks = await LooksAsync().WaitAsync(cancellationToken);
        return new EnginesReport([.. looks.Select(look => new EngineMachineReport(
            look.Machine.Name,
            look.Os,
            look.Machine.InstallsEnabled,
            [.. EngineCatalogue.All.Select(engine => look.Describe(engine, CannotInstallHere(look.Machine)))]))]);
    }

    /// <summary>Checks that the action is possible now and returns a one-time confirmation for it.</summary>
    public async Task<EngineConfirmation> ConfirmAsync(string? machineName, string? engine, string? action, CancellationToken cancellationToken)
    {
        EngineMachine machine = Allowed(machineName, engine, action);
        EngineMachineLook look = (await LooksAsync().WaitAsync(cancellationToken)).First(candidate => candidate.Machine.Name == machine.Name);
        EnsurePossible(look, engine!, action!);
        if (BusyReason() is { } busy)
        {
            throw new EngineInstallException(busy);
        }

        string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        DateTimeOffset expires = _clock.GetUtcNow() + ConfirmationLife;
        lock (_gate)
        {
            if (_confirmations.Count >= MaxConfirmations)
            {
                _confirmations.RemoveAt(0);
            }

            _confirmations.Add((token, expires, machine.Name, engine!, action!));
        }

        logger.LogInformation("Engine {Action} of {Engine} on {Machine} was asked for and waits for its confirmation.", action, engine, machine.Name);
        return new EngineConfirmation(token, expires);
    }

    /// <summary>Starts the confirmed action in the background and returns its job id. The confirmation is used up, even when the start is refused.</summary>
    public string Start(string? machineName, string? engine, string? action, string? token)
    {
        EngineMachine machine = Allowed(machineName, engine, action);
        if (!UseConfirmation(token, machine.Name, engine!, action!))
        {
            logger.LogWarning("Engine {Action} of {Engine} on {Machine} was refused: no valid confirmation.", action, engine, machine.Name);
            throw new EngineInstallException("The confirmation is missing, used, expired or for something else. Confirm the action again.", StatusCodes.Status403Forbidden);
        }

        Claim();
        // Asked again once the claim is visible to the others, so two long jobs cannot both see a free fleet.
        if (OthersBusyReason() is { } busy)
        {
            Release();
            logger.LogWarning("Engine {Action} of {Engine} on {Machine} was refused: {Reason}", action, engine, machine.Name, busy);
            throw new EngineInstallException(busy);
        }

        _jobs.Prune(_clock.GetUtcNow());
        var job = new EngineJob(machine.Name, engine!, action!, _clock.GetUtcNow());
        _jobs.Add(job.Id, job);
        logger.LogInformation("Engine {Action} of {Engine} on {Machine} started, job {Job}.", action, engine, machine.Name, job.Id);
        _ = Task.Run(() => RunAsync(job, machine));
        return job.Id;
    }

    /// <summary>The jobs of this run of the backend, oldest first. One that ended long ago is dropped.</summary>
    public IReadOnlyList<EngineJobStatus> Jobs()
    {
        _jobs.Prune(_clock.GetUtcNow());
        return [.. _jobs.All().OrderBy(job => job.StartedAtUtc).Select(job => job.Snapshot())];
    }

    /// <summary>Asks a job to stop. It ends as cancelled once what it left has been cleared. A job that has ended stays as it is.</summary>
    public void Cancel(string id)
    {
        EngineJob job = _jobs.Get(id) ?? throw new EngineInstallException("There is no such job.", StatusCodes.Status400BadRequest);
        if (job.State == JobState.Running)
        {
            logger.LogInformation("Engine {Action} of {Engine} on {Machine} was asked to stop, job {Job}.", job.Action, job.Engine, job.Machine, job.Id);
            job.RequestCancel();
        }
    }

    // The machine a request names, when the request is one this machine allows.
    private EngineMachine Allowed(string? machineName, string? engine, string? action)
    {
        if (action is not (EngineAction.Install or EngineAction.Uninstall))
        {
            throw new EngineInstallException("The action must be install or uninstall.", StatusCodes.Status400BadRequest);
        }

        if (engine is null || !EngineCatalogue.All.Contains(engine, StringComparer.Ordinal))
        {
            throw new EngineInstallException("The fleet does not know that engine.", StatusCodes.Status400BadRequest);
        }

        EngineMachine machine = EngineMachine.From(config(), _isThisMachine).FirstOrDefault(candidate => candidate.Name == machineName)
            ?? throw new EngineInstallException("The fleet does not know that machine.", StatusCodes.Status400BadRequest);
        if (!machine.InstallsEnabled)
        {
            logger.LogWarning("Engine {Action} of {Engine} on {Machine} was refused: installs are off for that machine.", action, engine, machine.Name);
            throw new EngineInstallException("Installing engines is turned off for that machine. Turn it on in the config file first.", StatusCodes.Status403Forbidden);
        }

        return engine == NodeApi.Junie
            ? throw new EngineInstallException("Junie Local is only detected. Install or remove it with its maker's own installer.")
            : machine;
    }

    private void EnsurePossible(EngineMachineLook look, string engine, string action)
    {
        EngineReport report = look.Describe(engine, CannotInstallHere(look.Machine));
        if (action == EngineAction.Install ? report.CanInstall : report.CanUninstall)
        {
            return;
        }

        string why = action == EngineAction.Uninstall && look.Problem is null
            ? CannotInstallHere(look.Machine) ?? "The fleet has no record of installing this engine there, so it does not remove it."
            : report.State == EngineReport.Installed ? $"{report.Label} is already installed there."
            : report.Reason ?? "That is not possible on this machine now.";
        throw new EngineInstallException(why);
    }

    private string? CannotInstallHere(EngineMachine machine) => machine.IsLocal && seams.Shells.IsWindowsService
        ? "The fleet runs as a Windows service, so it cannot install an engine for your account on this computer."
        : null;

    private bool UseConfirmation(string? token, string machine, string engine, string action)
    {
        byte[] given = Encoding.UTF8.GetBytes(token ?? string.Empty);
        DateTimeOffset now = _clock.GetUtcNow();
        lock (_gate)
        {
            _confirmations.RemoveAll(confirmation => confirmation.Expires <= now);
            int index = _confirmations.FindIndex(confirmation => CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(confirmation.Token), given));
            if (index < 0)
            {
                return false;
            }

            var found = _confirmations[index];
            _confirmations.RemoveAt(index);
            return found.Machine == machine && found.Engine == engine && found.Action == action;
        }
    }

    private void Claim()
    {
        lock (_gate)
        {
            if (_working)
            {
                throw new EngineInstallException(WorkingMessage);
            }

            _working = true;
        }
    }

    private void Release()
    {
        lock (_gate)
        {
            _working = false;
            _lastLook = null;
        }
    }

    private const string WorkingMessage = "Another engine install or uninstall is running. Wait until it has finished.";

    private string? BusyReason() => IsWorking ? WorkingMessage : OthersBusyReason();

    private string? OthersBusyReason() =>
        PlanRunning() ? "A plan is running or waiting to run. Wait until it has finished."
        : seams.OtherLongJob() is { } other ? $"{other} is running. Wait until it has finished."
        : null;

    // Plans that cannot be read count as running: the safe answer is to wait.
    private bool PlanRunning()
    {
        try
        {
            return seams.PlanRunning();
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "The plans could not be read, so no engine is installed or removed now.");
            return true;
        }
    }
}
