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

    public void Enqueue(string planId) => _channel.Writer.TryWrite(planId);

    public IAsyncEnumerable<string> ReadAll(CancellationToken stopping) => _channel.Reader.ReadAllAsync(stopping);

    // A request left over from an earlier run is dropped before Stop can reach this one, so none that is meant for it is lost.
    public bool TryClaim(string planId, CancellationTokenSource run)
    {
        _stopRequested.TryRemove(planId, out _);
        return _active.TryAdd(planId, run);
    }

    public void Release(string planId) => _active.TryRemove(planId, out _);

    // True while a run for the plan is in progress.
    public bool IsActive(string planId) => _active.ContainsKey(planId);

    // Cancels a run in progress and records that the stop came from the user. False when the plan has no run in progress.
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

    // Takes the pending stop request, if any: true only when the user asked for it.
    public bool TakeUserStop(string planId) => _stopRequested.TryRemove(planId, out bool userStop) && userStop;
}
