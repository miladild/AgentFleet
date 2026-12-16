namespace AgentFleet;

/// <summary>
/// Whether a plan runs or is approved, as the model lab asks it. The lab's status and its in-run checks ask every few seconds,
/// so they may use an answer up to one second old (<see cref="Cached"/>). A start always asks again (<see cref="Fresh"/>), so a
/// plan approved just before a start is never missed. Plan execution itself does not use this; it asks the plans directly.
/// </summary>
internal sealed class ModelLabPlanBusy
{
    /// <summary>How old a kept answer may be when a poll reads it.</summary>
    public static readonly TimeSpan CacheTime = TimeSpan.FromSeconds(1);

    private readonly Func<bool> _check;
    private readonly TimeProvider _clock;
    private readonly object _gate = new();
    private bool _busy;
    private DateTimeOffset? _checkedUtc;

    /// <summary>Creates the check over the plans' own answer. The clock decides when a kept answer is too old.</summary>
    /// <param name="check">Asks the plans whether one runs or is approved.</param>
    /// <param name="clock">The clock for the age of the kept answer. Tests replace it.</param>
    public ModelLabPlanBusy(Func<bool> check, TimeProvider clock)
    {
        _check = check;
        _clock = clock;
    }

    /// <summary>Asks the plans now, and keeps the answer for the polls that follow.</summary>
    public bool Fresh()
    {
        lock (_gate)
        {
            _busy = _check();
            _checkedUtc = _clock.GetUtcNow();
            return _busy;
        }
    }

    /// <summary>The kept answer while it is at most <see cref="CacheTime"/> old; otherwise a fresh answer.</summary>
    public bool Cached()
    {
        lock (_gate)
        {
            DateTimeOffset now = _clock.GetUtcNow();
            // A clock that moved back counts as no answer kept, so the check is asked again.
            if (_checkedUtc is { } checkedUtc && now >= checkedUtc && now - checkedUtc < CacheTime)
            {
                return _busy;
            }

            return Fresh();
        }
    }
}
