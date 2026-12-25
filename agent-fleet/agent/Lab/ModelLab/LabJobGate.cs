namespace AgentFleet;

/// <summary>
/// The one place that knows which long job uses the machines now. Model lab jobs (a comparison, a training run) take the
/// gate for their whole run and give it back when it ends, however it ends; only one of them runs at a time. The other long
/// jobs keep their own state and are watched here: a context-fit measurement, an Ollama update and an engine install. A lab job gets no lease
/// while another lab job holds the gate or a watched job runs, so the caller answers 409. The watched jobs, and the plan
/// approval, ask <see cref="Running"/> which of the jobs they must not overlap is running, and refuse in their own words.
/// </summary>
internal sealed class LabJobGate
{
    /// <summary>The kind a context-fit measurement is watched under.</summary>
    public const string FitMeasurement = "fit-measurement";

    /// <summary>The kind an Ollama update is watched under.</summary>
    public const string OllamaUpdate = "ollama-update";

    /// <summary>The kind an engine install or uninstall is watched under.</summary>
    public const string EngineInstall = "engine-install";

    /// <summary>The kind of the lab job that puts one question to the models of a training job.</summary>
    public const string Question = "question";

    private readonly object _gate = new();
    private readonly List<(string Kind, Func<bool> IsRunning)> _watched = [];
    private LabJobLease? _holder;

    /// <summary>Keeps the computer awake while a lab job holds the gate. The default leaves the computer's own sleep settings alone.</summary>
    public ISleepGuard SleepGuard { get; set; } = NoSleepGuard.Instance;

    /// <summary>The kind of job that holds the gate, or null when no lab job runs.</summary>
    public string? HeldBy
    {
        get
        {
            lock (_gate)
            {
                return _holder?.Kind;
            }
        }
    }

    /// <summary>Watches a long job that keeps its own state: while it runs no lab job starts, and the others can ask about it.</summary>
    public void Watch(string kind, Func<bool> isRunning)
    {
        lock (_gate)
        {
            _watched.Add((kind, isRunning));
        }
    }

    /// <summary>
    /// The first of the given kinds of long job that runs now, named so it can start a sentence ("A training job"), or null
    /// when none of them runs. With no kinds given, any long job counts.
    /// </summary>
    public string? Running(params string[] kinds)
    {
        (string Kind, Func<bool> IsRunning)[] watched;
        string? held;
        lock (_gate)
        {
            held = _holder?.Kind;
            watched = [.. _watched];
        }

        if (held is not null && Counts(held, kinds)) return Describe(held);

        // Asked outside the lock: each watched job reads its own state under its own lock.
        foreach ((string kind, Func<bool> isRunning) in watched)
        {
            if (Counts(kind, kinds) && isRunning()) return Describe(kind);
        }

        return null;
    }

    /// <summary>Why a lab job cannot start now, for its 409 answer.</summary>
    public string Refusal() => $"{Running() ?? "Another model lab job"} is running. Wait for it to finish or stop it.";

    /// <summary>
    /// Why no plan may start now, or null when one may: a job runs that has the graphics card or an engine that plans need. A comparison
    /// and a fit measurement are not among them, because they give way to a plan by themselves.
    /// </summary>
    public string? PlanRefusal() =>
        Running(ModelLabTrainingService.JobKind, Question, ModelLabRuntimeUpdateService.JobKind, OllamaUpdate, EngineInstall) is { } busy
            ? $"{busy} is running and uses a machine plans need. Wait until it has finished before starting a plan."
            : null;

    /// <summary>Takes the gate for a job of the given kind. Returns null when another lab job holds it or a watched job runs.</summary>
    public LabJobLease? TryAcquire(string kind)
    {
        (string Kind, Func<bool> IsRunning)[] watched;
        lock (_gate)
        {
            watched = [.. _watched];
        }

        if (watched.Any(job => job.IsRunning())) return null;

        var lease = new LabJobLease(this, kind);
        lock (_gate)
        {
            if (_holder is not null) return null;
            _holder = lease;
        }

        lease.KeepAwake(SleepGuard.Hold($"{Describe(kind)} is running"));
        return lease;
    }

    /// <summary>Clears the gate when the given lease is the one holding it.</summary>
    internal void Release(LabJobLease lease)
    {
        lock (_gate)
        {
            if (ReferenceEquals(_holder, lease)) _holder = null;
        }
    }

    private static bool Counts(string kind, string[] kinds) => kinds.Length == 0 || kinds.Contains(kind, StringComparer.Ordinal);

    private static string Describe(string kind) => kind switch
    {
        ModelLabComparisonService.JobKind => "A model comparison",
        ModelLabTrainingService.JobKind => "A model lab training job",
        ModelLabRuntimeUpdateService.JobKind => "A training environment update",
        Question => "A question to the lab's models",
        FitMeasurement => "A context-fit measurement",
        OllamaUpdate => "An Ollama update",
        EngineInstall => "An engine install or uninstall",
        _ => "Another long job",
    };
}

/// <summary>The right to run one lab job. Disposing it gives the gate back; disposing it twice does nothing more.</summary>
internal sealed class LabJobLease : IDisposable
{
    private readonly LabJobGate _gate;
    private IDisposable? _awake;
    private int _released;

    /// <summary>Creates the lease for a job of the given kind on the gate.</summary>
    internal LabJobLease(LabJobGate gate, string kind)
    {
        _gate = gate;
        Kind = kind;
    }

    /// <summary>The kind of job the lease is for, such as comparison.</summary>
    public string Kind { get; }

    /// <summary>Hands the lease what keeps the computer awake, to be let go with it.</summary>
    internal void KeepAwake(IDisposable awake) => _awake = awake;

    /// <summary>Gives the gate back and lets the computer sleep again.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _released, 1) != 0) return;
        _gate.Release(this);
        _awake?.Dispose();
    }
}
