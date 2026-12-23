namespace AgentFleet;

/// <summary>Why a request about an engine was refused or a job failed, as one plain sentence. <see cref="Status"/> is the HTTP answer.</summary>
internal sealed class EngineInstallException(string message, int status = StatusCodes.Status409Conflict) : Exception(message)
{
    /// <summary>The HTTP status the request receives.</summary>
    public int Status { get; } = status;
}

/// <summary>The words for what can be done with an engine.</summary>
internal static class EngineAction
{
    /// <summary>Install the pinned version.</summary>
    public const string Install = "install";

    /// <summary>Remove an install the fleet made.</summary>
    public const string Uninstall = "uninstall";
}

/// <summary>The answer of GET /api/engines.</summary>
internal sealed record EnginesReport(IReadOnlyList<EngineMachineReport> Machines);

/// <summary>One computer and the engines on it. The name is that of its first machine entry in the config.</summary>
internal sealed record EngineMachineReport(string Name, string Os, bool InstallsEnabled, IReadOnlyList<EngineReport> Engines);

/// <summary>One engine on one computer. The version is null when it is not known.</summary>
internal sealed record EngineReport(
    string Id,
    string Label,
    string State,
    string? Version,
    string Fit,
    string? Reason,
    bool CanInstall,
    bool CanUninstall,
    IReadOnlyList<string> ManualSteps)
{
    /// <summary>The state of an engine that is on the machine.</summary>
    public const string Installed = "installed";

    /// <summary>The state of an engine that was looked for and not found.</summary>
    public const string Absent = "absent";

    /// <summary>The state of an engine on a machine that could not be checked.</summary>
    public const string Unknown = "unknown";
}

/// <summary>A one-time confirmation for one action on one engine of one machine.</summary>
internal sealed record EngineConfirmation(string Token, DateTimeOffset ExpiresAtUtc);

/// <summary>One job as the API shows it.</summary>
internal sealed record EngineJobStatus(
    string Id, string Machine, string Engine, string Action, string State, string Stage, long? DoneBytes, long? TotalBytes, string? Message);

/// <summary>What the install service needs from outside.</summary>
/// <param name="Shells">Runs the fixed scripts on this computer and on the machines.</param>
/// <param name="Download">Downloads one pinned file into a folder, checks it and returns its path (see <see cref="EngineDownloader"/>).</param>
/// <param name="OllamaVersions">Asks an Ollama server for its version.</param>
/// <param name="Answers">Whether the machine entry with this name answered its last health check. Nothing is asked for it.</param>
/// <param name="PlanRunning">Whether a plan runs or waits to run.</param>
/// <param name="OtherLongJob">The other long job that runs now, named so it can start a sentence, or null.</param>
/// <param name="IsThisMachine">Whether an address is this computer's; the default is the fleet's usual rule.</param>
/// <param name="Clock">The clock for expiry times; the default is the system's.</param>
internal sealed record EngineInstallSeams(
    IEngineShellFactory Shells,
    Func<EngineFile, string, Action<long>, CancellationToken, Task<string>> Download,
    IOllamaVersionProbe OllamaVersions,
    Func<string, bool> Answers,
    Func<bool> PlanRunning,
    Func<string?> OtherLongJob,
    Func<Uri, bool>? IsThisMachine = null,
    TimeProvider? Clock = null);

/// <summary>One install or uninstall that runs in the background.</summary>
internal sealed class EngineJob(string machine, string engine, string action, DateTimeOffset now) : BackgroundJob(JobState.Running, now)
{
    private string _stage = "Checking the machine";
    private long? _done;
    private long? _total;

    /// <summary>The id the job is followed and cancelled by.</summary>
    public string Id { get; } = Guid.NewGuid().ToString("N");

    /// <summary>The machine's name.</summary>
    public string Machine => machine;

    /// <summary>The engine's id.</summary>
    public string Engine => engine;

    /// <summary>What the job does: install or uninstall.</summary>
    public string Action => action;

    /// <summary>Says what the job does now, with the size of the work when it is known.</summary>
    public void Enter(string stage, long? totalBytes = null)
    {
        lock (Gate)
        {
            _stage = stage;
            _done = totalBytes is null ? null : 0;
            _total = totalBytes;
        }
    }

    /// <summary>Says how many bytes of the present stage are done.</summary>
    public void Report(long doneBytes)
    {
        lock (Gate)
        {
            _done = doneBytes;
        }
    }

    /// <summary>Ends the job.</summary>
    public void Finish(JobState state, string message, DateTimeOffset at)
    {
        lock (Gate)
        {
            State = state;
            Error = message;
            FinishedAtUtc = at;
        }
    }

    /// <summary>The job as the API shows it.</summary>
    public EngineJobStatus Snapshot()
    {
        lock (Gate)
        {
            return new EngineJobStatus(Id, machine, engine, action, State.ToWire(), _stage, _done, _total, Error);
        }
    }
}
