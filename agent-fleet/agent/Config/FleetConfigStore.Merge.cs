namespace AgentFleet;

/// <summary>
/// The merge side of the config store: applies the web UI's node and tool updates to the config as it was saved,
/// so the parts the form does not send survive the save.
/// </summary>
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
            node.ClearOllamaUpdate ? null : node.OllamaUpdate ?? previous?.OllamaUpdate,
            node.AttemptMinutes,
            KeptEngineInstall(node, previous),
            previous?.FreeGraphicsMemoryMiB);

    // The permission to install engines is given in the file, for one computer. A save cannot add it, and a save that points the
    // machine or its SSH workspace somewhere else drops it, so it never moves to a computer it was not given for.
    private static FleetEngineInstallConfig? KeptEngineInstall(FleetConfigNodeUpdate node, FleetNodeConfig? previous)
    {
        bool sameComputer = previous is not null &&
            OllamaAddress.TryGetRoot(node.Url, out Uri now) && OllamaAddress.TryGetRoot(previous.Url, out Uri before) &&
            string.Equals(now.Host, before.Host, StringComparison.OrdinalIgnoreCase) &&
            (node.ClearWorkspace ? null : node.Workspace ?? previous.Workspace) == previous.Workspace;
        return sameComputer ? previous!.EngineInstall : null;
    }

    /// <summary>
    /// Builds the tool table from the on and off switches the panel sends. The web_fetch entry is kept whole, because
    /// its host lists are edited only through the file, never by a switch in the panel.
    /// </summary>
    /// <param name="current">The tool table as it is saved now.</param>
    /// <param name="requested">The switches from the panel, or null when the panel sent none.</param>
    /// <returns>The new tool table, or null when there were no switches to apply.</returns>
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
