using System.Collections.Concurrent;

namespace AgentFleet;

/// <summary>One routing decision: when it was made, the node it chose and the reason.</summary>
internal sealed record FleetActivityEntry(DateTimeOffset TimestampUtc, string Node, string Reason);

/// <summary>
/// Small in-memory ring buffer of recent routing decisions, for the status panel.
/// Not persisted - restarting the backend clears it, which is fine for a "what's it
/// been doing lately" view.
/// </summary>
internal sealed class FleetActivityLog
{
    private const int MaxEntries = 25;
    private readonly ConcurrentQueue<FleetActivityEntry> _entries = new();

    /// <summary>Adds a routing decision and drops the oldest ones once the log is full.</summary>
    /// <param name="node">The node the request was sent to.</param>
    /// <param name="reason">Why that node was chosen, in words for the status panel.</param>
    public void Record(string node, string reason)
    {
        _entries.Enqueue(new FleetActivityEntry(DateTimeOffset.UtcNow, node, reason));
        while (_entries.Count > MaxEntries && _entries.TryDequeue(out _))
        {
        }
    }

    /// <summary>Returns the retained decisions, newest first.</summary>
    public IReadOnlyList<FleetActivityEntry> Recent() => _entries.Reverse().ToList();
}
