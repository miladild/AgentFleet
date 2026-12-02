using System.Collections.Concurrent;
using System.Globalization;

namespace AgentFleet;

/// <summary>Tracks the machines whose model load is currently being measured.</summary>
internal sealed class MeasuringMachines
{
    private readonly ConcurrentDictionary<string, byte> _addresses = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Marks the machine at this address as having a model load being measured.</summary>
    public void Begin(Uri root) => _addresses[NormalizeAddress(root)] = 0;

    /// <summary>Clears the measuring mark for the machine at this address.</summary>
    public void End(Uri root) => _addresses.TryRemove(NormalizeAddress(root), out _);

    /// <summary>Whether the machine at this address is being measured right now.</summary>
    public bool IsMeasuring(Uri root) => _addresses.ContainsKey(NormalizeAddress(root));

    /// <summary>The key that compares machines: the host in lower case without brackets, and the port.</summary>
    internal static string NormalizeAddress(Uri root) =>
        $"{root.IdnHost.Trim('[', ']').ToLowerInvariant()}:{root.Port.ToString(CultureInfo.InvariantCulture)}";
}
