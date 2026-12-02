using System.Collections.Concurrent;
using System.Threading.Channels;

namespace AgentFleet;

/// <summary>
/// The plan queue behind <see cref="PlanRunner"/>: the plans waiting to run, the runs in progress with their cancellation
/// sources, and the stop requests made for those runs. It keeps the state only. What a run does, and what a failed run
/// leaves behind, stays with the runner.
/// </summary>
internal sealed class PlanRunQueue
{
    private readonly Channel<string> _channel = Channel.CreateUnbounded<string>();
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _active = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, bool> _stopRequested = new(StringComparer.Ordinal);

    /// <summary>Adds a plan to the queue of plans waiting to run.</summary>
    public void Enqueue(string planId) => _channel.Writer.TryWrite(planId);

    /// <summary>Reads the queued plan ids in the order they were queued, until the stopping token is cancelled.</summary>
    public IAsyncEnumerable<string> ReadAll(CancellationToken stopping) => _channel.Reader.ReadAllAsync(stopping);

    /// <summary>
    /// Claims the run slot for a plan. A stop request left over from an earlier run is dropped first, so none meant for this run is
    /// lost. False when the plan already has a run in progress.
    /// </summary>
    public bool TryClaim(string planId, CancellationTokenSource run)
    {
        _stopRequested.TryRemove(planId, out _);
        return _active.TryAdd(planId, run);
    }

    /// <summary>Removes the plan's run from the runs in progress.</summary>
    public void Release(string planId) => _active.TryRemove(planId, out _);

    /// <summary>True while a run for the plan is in progress.</summary>
    public bool IsActive(string planId) => _active.ContainsKey(planId);

    /// <summary>Cancels a run in progress and records that the stop came from the user. False when the plan has no run in progress.</summary>
    public bool TryCancelActive(string planId)
    {
        if (!_active.TryGetValue(planId, out CancellationTokenSource? active))
        {
            return false;
        }

        _stopRequested[planId] = true;
        active.Cancel();
        return true;
    }

    /// <summary>Takes the pending stop request, if any: true only when the user asked for it.</summary>
    public bool TakeUserStop(string planId) => _stopRequested.TryRemove(planId, out bool userStop) && userStop;
}
