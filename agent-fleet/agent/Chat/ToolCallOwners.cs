namespace AgentFleet;

/// <summary>
/// Which machine made each of the latest tool calls, by the call's id. A chat's tool results come back in a new request that says
/// nothing about the machine that asked for them. Only the latest calls are kept, and nothing survives a restart: the results of a
/// call that is not known here go to the fallback machine.
/// </summary>
internal sealed class ToolCallOwners
{
    /// <summary>How many calls are remembered. A call is followed by its result within minutes, so older ones are of no use.</summary>
    public const int Kept = 500;

    private readonly object _gate = new();
    private readonly Dictionary<string, string> _machines = new(StringComparer.Ordinal);
    private readonly Queue<string> _oldestFirst = new();

    /// <summary>Remembers that a machine made these calls. When an engine uses an id again, the latest machine counts.</summary>
    public void Remember(IEnumerable<string> callIds, string machine)
    {
        lock (_gate)
        {
            foreach (string id in callIds)
            {
                if (_machines.TryAdd(id, machine))
                {
                    _oldestFirst.Enqueue(id);
                }
                else
                {
                    _machines[id] = machine;
                }
            }

            while (_oldestFirst.Count > Kept)
            {
                _machines.Remove(_oldestFirst.Dequeue());
            }
        }
    }

    /// <summary>The machine that made a call, or null when it is not known.</summary>
    public string? MachineOf(string callId)
    {
        lock (_gate)
        {
            return _machines.GetValueOrDefault(callId);
        }
    }
}
