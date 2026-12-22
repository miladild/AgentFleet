using System.Collections.Concurrent;
using System.Globalization;

namespace AgentFleet;

/// <summary>
/// Counts the model requests the fleet has open to each engine (one server: a host and a port), so that nothing turns an engine
/// off while it is answering the fleet. A request counts from the moment it is sent until its answer, or its stream, has ended.
/// Requests other programs send to the same engine are not seen here.
/// </summary>
internal sealed class EngineRequests
{
    private readonly ConcurrentDictionary<string, int> _open = new(StringComparer.Ordinal);

    /// <summary>The counter the backend's model clients share.</summary>
    public static EngineRequests Shared { get; } = new();

    /// <summary>Counts one request to the engine at this address until the returned value is disposed.</summary>
    /// <param name="address">Any address of the engine; only its host and port are used.</param>
    public IDisposable Begin(Uri address)
    {
        string key = KeyOf(address);
        _open.AddOrUpdate(key, 1, (_, count) => count + 1);
        return new Ending(this, key);
    }

    /// <summary>True while the fleet has a request open to the engine at this address.</summary>
    /// <param name="address">Any address of the engine; only its host and port are used.</param>
    public bool IsServing(Uri address) => _open.TryGetValue(KeyOf(address), out int count) && count > 0;

    private void End(string key)
    {
        if (_open.AddOrUpdate(key, 0, (_, count) => Math.Max(0, count - 1)) == 0)
        {
            // Dropped only while still zero, so a request that began in between keeps its count.
            ((ICollection<KeyValuePair<string, int>>)_open).Remove(new KeyValuePair<string, int>(key, 0));
        }
    }

    // The host in lower case without the brackets of an IPv6 address, and the port.
    private static string KeyOf(Uri address) =>
        $"{address.IdnHost.Trim('[', ']').ToLowerInvariant()}:{address.Port.ToString(CultureInfo.InvariantCulture)}";

    private sealed class Ending(EngineRequests owner, string key) : IDisposable
    {
        private int _ended;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _ended, 1) == 0)
            {
                owner.End(key);
            }
        }
    }
}
