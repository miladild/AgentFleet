namespace AgentFleet;

/// <summary>
/// The one-at-a-time rule for model lab jobs that run for a long time: a comparison now, a training run later. A job takes
/// the gate for its whole run and gives it back when it ends, however it ends. A second start while the gate is held gets
/// no lease, so the caller answers 409.
/// </summary>
internal sealed class LabJobGate
{
    private readonly object _gate = new();
    private LabJobLease? _holder;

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

    /// <summary>Takes the gate for a job of the given kind. Returns null when another lab job holds it.</summary>
    public LabJobLease? TryAcquire(string kind)
    {
        lock (_gate)
        {
            if (_holder is not null) return null;
            _holder = new LabJobLease(this, kind);
            return _holder;
        }
    }

    /// <summary>Clears the gate when the given lease is the one holding it.</summary>
    internal void Release(LabJobLease lease)
    {
        lock (_gate)
        {
            if (ReferenceEquals(_holder, lease)) _holder = null;
        }
    }
}

/// <summary>The right to run one lab job. Disposing it gives the gate back; disposing it twice does nothing more.</summary>
internal sealed class LabJobLease : IDisposable
{
    private readonly LabJobGate _gate;
    private int _released;

    /// <summary>Creates the lease for a job of the given kind on the gate.</summary>
    internal LabJobLease(LabJobGate gate, string kind)
    {
        _gate = gate;
        Kind = kind;
    }

    /// <summary>The kind of job the lease is for, such as comparison.</summary>
    public string Kind { get; }

    /// <summary>Gives the gate back.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _released, 1) == 0) _gate.Release(this);
    }
}
