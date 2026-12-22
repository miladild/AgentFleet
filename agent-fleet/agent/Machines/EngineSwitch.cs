using System.Globalization;

namespace AgentFleet;

/// <summary>
/// One engine a switch left unused, to be turned off: which kind it is, where its API is, whether it runs on this computer, how
/// the owner knows the machine, and (for Ollama) the models no machine names there any more.
/// </summary>
/// <param name="Api">The engine's kind, a NodeApi value: ollama, openai, magnitude or junie.</param>
/// <param name="Root">The engine's API root (scheme, host and port).</param>
/// <param name="ThisComputer">The engine runs on the computer the backend runs on.</param>
/// <param name="Where">Where it is, as it is written in a message: "on this computer" or "on machine "name"".</param>
/// <param name="Models">For Ollama, the models to unload when they are loaded; empty for the other kinds.</param>
internal sealed record EngineTarget(string Api, Uri Root, bool ThisComputer, string Where, IReadOnlyList<string> Models);

/// <summary>
/// Decides, from the machines before and after a save, which engines the save left unused. Only a save that changed a machine's
/// engine (its api) or its address counts as a switch; then, on every computer such a machine pointed at before or after, an
/// engine that no machine uses any more is a target. An engine is one server: a computer and a port. A Magnitude or Junie Local
/// machine also uses the Ollama beside it (port 11434: the routing model and downloads), so that Ollama is never a whole target;
/// from an Ollama only the models no machine on it names any more are unloaded, and never the routing model. A machine turned off
/// by its setting uses nothing.
/// </summary>
internal static class EngineSwitch
{
    private const string ThisComputerKey = "this computer";

    /// <summary>True when a machine kept its name but got another engine or another address.</summary>
    public static bool Switched(IReadOnlyList<FleetNodeDefinition> before, IReadOnlyList<FleetNodeDefinition> after) =>
        ChangedPairs(before, after).Any();

    /// <summary>The engines the save left unused, in the order the machines are listed before the save; empty when nothing switched.</summary>
    /// <param name="before">The machines in use before the save.</param>
    /// <param name="after">The machines as saved.</param>
    /// <param name="triageModel">The routing model, which is never unloaded.</param>
    /// <param name="isThisComputer">True for an address on the computer the backend runs on.</param>
    public static IReadOnlyList<EngineTarget> Targets(IReadOnlyList<FleetNodeDefinition> before, IReadOnlyList<FleetNodeDefinition> after,
        string? triageModel, Func<Uri, bool> isThisComputer)
    {
        HashSet<string> computers = new(StringComparer.Ordinal);
        foreach ((FleetNodeDefinition old, FleetNodeDefinition now) in ChangedPairs(before, after))
        {
            computers.Add(ComputerOf(old.OpenAiEndpoint, isThisComputer));
            computers.Add(ComputerOf(now.OpenAiEndpoint, isThisComputer));
        }

        if (computers.Count == 0)
        {
            return [];
        }

        Usage used = Usage.Of(after, isThisComputer);
        var targets = new List<EngineTarget>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (FleetNodeDefinition node in before.Where(node => !node.IsTurnedOff))
        {
            Uri root = OllamaAddress.RootOf(node.OpenAiEndpoint);
            string computer = ComputerOf(root, isThisComputer);
            string server = ServerKey(computer, root);
            if (!computers.Contains(computer) || !seen.Add(server))
            {
                continue;
            }

            if (node.IsOllama)
            {
                // Every model the machines on this Ollama named before, less what is still named there and the routing model.
                string[] stale = [.. before
                    .Where(other => !other.IsTurnedOff && other.IsOllama && ServerKey(ComputerOf(other.OpenAiEndpoint, isThisComputer), OllamaAddress.RootOf(other.OpenAiEndpoint)) == server)
                    .Select(other => other.Model)
                    .Where(model => !used.Names(server, model) && !SameModel(model, triageModel))
                    .Distinct(StringComparer.OrdinalIgnoreCase)];
                if (stale.Length > 0)
                {
                    targets.Add(new EngineTarget(NodeApi.Ollama, root, computer == ThisComputerKey, WhereOf(computer, node), stale));
                }
            }
            else if (!used.Servers.Contains(server))
            {
                string api = node.IsMagnitude ? NodeApi.Magnitude : node.IsJunie ? NodeApi.Junie : NodeApi.OpenAi;
                targets.Add(new EngineTarget(api, root, computer == ThisComputerKey, WhereOf(computer, node), []));
            }
        }

        return targets;
    }

    /// <summary>True when two model names mean the same Ollama model: a name without a tag is the "latest" one.</summary>
    public static bool SameModel(string? first, string? second) =>
        first is not null && second is not null &&
        string.Equals(WithTag(first.Trim()), WithTag(second.Trim()), StringComparison.OrdinalIgnoreCase);

    // The machines present before and after under the same name whose engine kind or address changed.
    private static IEnumerable<(FleetNodeDefinition Before, FleetNodeDefinition After)> ChangedPairs(
        IReadOnlyList<FleetNodeDefinition> before, IReadOnlyList<FleetNodeDefinition> after) =>
        from now in after
        let old = before.FirstOrDefault(candidate => string.Equals(candidate.Name, now.Name, StringComparison.Ordinal))
        where old is not null && (KindOf(old) != KindOf(now) || Uri.Compare(old.OpenAiEndpoint, now.OpenAiEndpoint,
            UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) != 0)
        select (old, now);

    private static string KindOf(FleetNodeDefinition node) =>
        node.IsOllama ? NodeApi.Ollama : node.IsMagnitude ? NodeApi.Magnitude : node.IsJunie ? NodeApi.Junie : NodeApi.OpenAi;

    // The computer an address is on: every address of this computer (127.0.0.1, localhost, its name, its network addresses) is one.
    private static string ComputerOf(Uri address, Func<Uri, bool> isThisComputer) =>
        isThisComputer(address) ? ThisComputerKey : address.IdnHost.Trim('[', ']').ToLowerInvariant();

    private static string ServerKey(string computer, Uri root) => $"{computer}|{root.Port.ToString(CultureInfo.InvariantCulture)}";

    // The owner knows another computer by the machines that use it, not by its address.
    private static string WhereOf(string computer, FleetNodeDefinition node) =>
        computer == ThisComputerKey ? "on this computer" : $"on machine \"{node.Name}\"";

    private static string WithTag(string name) => name.Contains(':', StringComparison.Ordinal) ? name : $"{name}:latest";

    // What the machines as saved use: every server any of them points at (with the Ollama beside a Magnitude or Junie Local
    // server), and the model names each server is asked for.
    private sealed class Usage
    {
        public HashSet<string> Servers { get; } = new(StringComparer.Ordinal);

        private readonly List<(string Server, string Model)> _models = [];

        public static Usage Of(IReadOnlyList<FleetNodeDefinition> nodes, Func<Uri, bool> isThisComputer)
        {
            var usage = new Usage();
            foreach (FleetNodeDefinition node in nodes.Where(node => !node.IsTurnedOff))
            {
                Uri root = OllamaAddress.RootOf(node.OpenAiEndpoint);
                string server = ServerKey(ComputerOf(root, isThisComputer), root);
                usage.Servers.Add(server);
                usage._models.Add((server, node.Model));
                if (node.HoldsOneModel)
                {
                    Uri beside = OllamaAddress.RootOf(NodeApi.OllamaBeside(node.OpenAiEndpoint));
                    usage.Servers.Add(ServerKey(ComputerOf(beside, isThisComputer), beside));
                }
            }

            return usage;
        }

        public bool Names(string server, string model) =>
            _models.Any(entry => entry.Server == server && SameModel(entry.Model, model));
    }
}
