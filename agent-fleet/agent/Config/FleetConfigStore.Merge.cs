namespace AgentFleet;

internal sealed partial class FleetConfigStore
{
    /// <summary>
    /// A machine as the web UI saved it, with what the UI does not send taken from the machine as it was saved before: a
    /// block the form never shows (the worker workspace, the Ollama update account) must survive a save from the form.
    /// </summary>
    internal static FleetNodeConfig MergeNode(FleetConfigNodeUpdate node, FleetNodeConfig? previous) =>
        new(
            node.Name.Trim(),
            node.Url.Trim(),
            node.Model.Trim(),
            node.Purpose,
            node.Tier,
            node.Vision,
            node.Fallback,
            node.ContextLength,
            node.Api,
            node.Caveman ?? previous?.Caveman,
            node.Ponytail ?? previous?.Ponytail,
            node.ClearWorkspace ? null : node.Workspace ?? previous?.Workspace,
            node.Thinking ?? previous?.Thinking,
            NodeVisionMode.Resolve(node.Vision, node.VisionMode, previous?.VisionMode),
            node.ClearOllamaUpdate ? null : node.OllamaUpdate ?? previous?.OllamaUpdate);

    // The web_fetch entry is kept whole: its host lists are edited only through the file, never by a switch in the panel.
    internal static Dictionary<string, FleetToolConfig>? MergeToolSwitches(
        IReadOnlyDictionary<string, FleetToolConfig> current,
        IReadOnlyDictionary<string, bool>? requested)
    {
        if (requested is not { Count: > 0 })
        {
            return null;
        }

        Dictionary<string, FleetToolConfig> merged = requested.ToDictionary(kv => kv.Key, kv => new FleetToolConfig(kv.Value), StringComparer.Ordinal);
        if (current.TryGetValue("webFetch", out FleetToolConfig? webFetchConfig))
        {
            merged["webFetch"] = webFetchConfig;
        }

        return merged;
    }
}
