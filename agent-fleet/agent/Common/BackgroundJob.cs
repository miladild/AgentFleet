namespace AgentFleet;

/// <summary>The lifecycle states of a background job. <see cref="JobStates.ToWire"/> gives the lowercase word the API and the web UI show.</summary>
internal enum JobState
{
    /// <summary>Accepted and waiting for its turn (Ollama updates run one at a time).</summary>
    Queued,

    /// <summary>Working.</summary>
    Running,

    /// <summary>Finished successfully (a model download or an Ollama update).</summary>
    Done,

    /// <summary>Finished a full measurement (a context-fit probe).</summary>
    Complete,

    /// <summary>Ended with an error.</summary>
    Failed,

    /// <summary>Stopped on request.</summary>
    Cancelled,

    /// <summary>Ended early, for example when the service restarted or the time limit was reached, so the result is partial.</summary>
    Incomplete
}

/// <summary>Turns a <see cref="JobState"/> into the word that the API and the web UI use.</summary>
internal static class JobStates
{
    /// <summary>Returns the wire word for a state, such as "running" or "complete".</summary>
    internal static string ToWire(this JobState state) => state switch
    {
        JobState.Queued => "queued",
        JobState.Running => "running",
        JobState.Done => "done",
        JobState.Complete => "complete",
        JobState.Failed => "failed",
        JobState.Cancelled => "cancelled",
        JobState.Incomplete => "incomplete",
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "Not a job state.")
    };
}

/// <summary>
/// The state, timing and cancellation that every background job shares. A subclass takes <see cref="Gate"/> around its
/// own multi-field updates, and the properties here read under the same gate, so a snapshot never mixes two updates.
/// </summary>
internal abstract class BackgroundJob
{
    private static readonly TimeSpan KeepFinished = TimeSpan.FromMinutes(15);

    private JobState _state;
    private string? _error;
    private DateTimeOffset? _finishedAtUtc;

    /// <summary>Creates a job in its first state, started at the given time.</summary>
    protected BackgroundJob(JobState initialState, DateTimeOffset startedAtUtc)
    {
        _state = initialState;
        StartedAtUtc = startedAtUtc;
    }

    /// <summary>The lock that guards the state fields and any subclass field that changes with them.</summary>
    protected object Gate { get; } = new();

    /// <summary>The token that stops the job's work when it is cancelled.</summary>
    public CancellationTokenSource Cancellation { get; } = new();

    /// <summary>When the job was started or queued.</summary>
    public DateTimeOffset StartedAtUtc { get; }

    /// <summary>The job's current state.</summary>
    public JobState State
    {
        get { lock (Gate) return _state; }
        protected set { lock (Gate) _state = value; }
    }

    /// <summary>The message for the error or the reason the job ended, or null when there is none.</summary>
    public string? Error
    {
        get { lock (Gate) return _error; }
        protected set { lock (Gate) _error = value; }
    }

    /// <summary>When the job ended, or null while it has not.</summary>
    public DateTimeOffset? FinishedAtUtc
    {
        get { lock (Gate) return _finishedAtUtc; }
        protected set { lock (Gate) _finishedAtUtc = value; }
    }

    /// <summary>Asks the job's work to stop. The subclass decides which state the job ends in.</summary>
    public void RequestCancel() => Cancellation.Cancel();

    /// <summary>True when the job has ended more than fifteen minutes before <paramref name="now"/>, so the registry may drop it.</summary>
    public bool IsPrunable(DateTimeOffset now)
    {
        lock (Gate)
        {
            return _state is not (JobState.Queued or JobState.Running) && _finishedAtUtc < now - KeepFinished;
        }
    }
}
