namespace AgentFleet;

/// <summary>
/// The normalizing side of the config store: fills in the roles and defaults a hand-written file may leave out,
/// trims and lowercases the fields the code compares, and fixes the address form of each machine.
/// </summary>
internal sealed partial class FleetConfigStore
{
    private static FleetConfig Prepare(FleetConfig config)
    {
        FleetConfig normalized = Normalize(config);
        Validate(normalized);
        return normalized;
    }

    // A tools key is a dictionary key, not a property name, so the case rule does not reach it. The web_fetch entry is
    // the one the code reads, so "WebFetch" carries its list under the exact key. If both spellings are present the
    // exact key wins; between two spellings in other cases, the first one in the file is kept.
    private static Dictionary<string, FleetToolConfig> CanonicalToolKeys(IReadOnlyDictionary<string, FleetToolConfig> tools)
    {
        var canonical = new Dictionary<string, FleetToolConfig>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, FleetToolConfig> pair in tools)
        {
            if (pair.Key == "webFetch")
            {
                canonical["webFetch"] = pair.Value;
            }
            else if (string.Equals(pair.Key, "webFetch", StringComparison.OrdinalIgnoreCase))
            {
                canonical.TryAdd("webFetch", pair.Value);
            }
            else
            {
                canonical[pair.Key] = pair.Value;
            }
        }

        return canonical;
    }

    // Fills in the roles a config file may leave out, so a hand-written or older file
    // still loads: no tier means standard, vision nodes carry no tier and never act as
    // the fallback, and with no explicit fallback the first heavy text node takes it
    // (else the first text node).
    private static FleetConfig Normalize(FleetConfig config)
    {
        List<FleetNodeConfig> nodes = NormalizeNodes(config.Nodes);
        EnsureFallback(nodes);

        return config with
        {
            Nodes = nodes,
            Tools = NormalizeTools(config.Tools),
            McpServers = config.McpServers is null
                ? new Dictionary<string, FleetMcpServerConfig>(StringComparer.Ordinal)
                : config.McpServers.ToDictionary(
                    server => server.Key,
                    server => server.Value with { Type = server.Value.Type.Trim().ToLowerInvariant() },
                    StringComparer.Ordinal),
            // Clamped here, where every load and every save passes, so the file and the API show the wait that is in use.
            ChatApprovals = config.ChatApprovals is null
                ? null
                : config.ChatApprovals.Resolved(),
            WeeklyProbe = config.WeeklyProbe?.Normalized()
        };
    }

    private static List<FleetNodeConfig> NormalizeNodes(IEnumerable<FleetNodeConfig> nodes) =>
        [.. nodes
            .Select(node => NormalizeNodeFields(node) with
            {
                Tier = node.Vision ? null : string.IsNullOrWhiteSpace(node.Tier) ? FleetTiers.Standard : node.Tier.Trim().ToLowerInvariant(),
                Fallback = !node.Vision && node.Fallback
            })];

    private static FleetNodeConfig NormalizeNodeFields(FleetNodeConfig node) => node with
    {
        Url = NormalizeUrl(node.Url, node.Api?.Trim().ToLowerInvariant()),
        Api = string.IsNullOrWhiteSpace(node.Api) ? null : node.Api.Trim().ToLowerInvariant(),
        Caveman = AgentStylePrompt.Normalize(node.Caveman),
        Ponytail = AgentStylePrompt.Normalize(node.Ponytail),
        Thinking = string.IsNullOrWhiteSpace(node.Thinking) ? null : node.Thinking.Trim().ToLowerInvariant(),
        OllamaUpdate = node.OllamaUpdate?.Normalized(),
        // A vision machine always has a mode (ondemand when none is given); a text machine keeps only what was written, so Validate can refuse it.
        VisionMode = node.Vision
            ? NodeVisionMode.Normalize(node.VisionMode)
            : string.IsNullOrWhiteSpace(node.VisionMode) ? null : NodeVisionMode.Canonical(node.VisionMode),
        Workspace = node.Workspace is null ? null : NormalizeWorkspace(node.Workspace)
    };

    private static FleetWorkerWorkspaceConfig NormalizeWorkspace(FleetWorkerWorkspaceConfig workspace) => workspace with
    {
        Host = workspace.Host?.Trim() ?? string.Empty,
        User = workspace.User?.Trim() ?? string.Empty,
        KeyPath = workspace.KeyPath?.Trim() ?? string.Empty,
        HostKey = workspace.HostKey?.Trim() ?? string.Empty,
        Root = workspace.Root?.Trim().Replace('\\', '/') ?? string.Empty,
        Platform = workspace.Platform?.Trim().ToLowerInvariant() ?? string.Empty
    };

    // With no explicit fallback, the first heavy text node takes the role, else the first text node.
    private static void EnsureFallback(List<FleetNodeConfig> nodes)
    {
        if (nodes.Any(node => node.Fallback))
        {
            return;
        }

        int index = nodes.FindIndex(node => !node.Vision && node.Tier == FleetTiers.Heavy);
        if (index < 0)
        {
            index = nodes.FindIndex(node => !node.Vision);
        }

        if (index >= 0)
        {
            nodes[index] = nodes[index] with { Fallback = true };
        }
    }

    // A hand-written file may have no tools section at all: every tool is then on, the same as with an empty section.
    private static IReadOnlyDictionary<string, FleetToolConfig> NormalizeTools(IReadOnlyDictionary<string, FleetToolConfig>? tools) =>
        CanonicalToolKeys(tools ?? new Dictionary<string, FleetToolConfig>()).ToDictionary(
            pair => pair.Key,
            pair => pair.Key == "webFetch" ? NormalizeWebFetchTool(pair.Value) : pair.Value,
            StringComparer.Ordinal);

    private static FleetToolConfig NormalizeWebFetchTool(FleetToolConfig tool) => tool with
    {
        Enabled = true,
        AllowedInternalHosts = WebFetchHosts.NormalizeAllowedInternalHosts(tool.AllowedInternalHosts),
        AllowedHosts = tool.AllowedHosts is null ? null : WebFetchHosts.NormalizeAllowedHosts(tool.AllowedHosts)
    };

    /// <summary>
    /// Adds the API path to a plain http or https address that has no path, so the address Ollama or Magnitude prints works:
    /// /v1, or /inference/v1 for a Magnitude node. A Magnitude node written with /v1 gets /inference/v1, where Magnitude
    /// serves it. Doing it here means a node added by hand, from the Config panel or by a script cannot stop the backend
    /// from starting over a missing suffix.
    /// </summary>
    /// <param name="url">The address as written.</param>
    /// <param name="api">The node's api setting, already trimmed and lowercased; null for Ollama.</param>
    /// <returns>The address with the API path added when it was a bare host address; otherwise the trimmed address unchanged.</returns>
    internal static string NormalizeUrl(string url, string? api = null)
    {
        string trimmed = (url ?? string.Empty).Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri) || uri.Scheme is not ("http" or "https"))
        {
            return trimmed;
        }

        string path = uri.AbsolutePath.TrimEnd('/');
        if (path.Length == 0 && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment))
        {
            return trimmed.TrimEnd('/') + NodeApi.PathFor(api);
        }

        string bare = trimmed.TrimEnd('/');
        if (NodeApi.IsMagnitude(api) && string.Equals(path, NodeApi.OpenAiPath, StringComparison.OrdinalIgnoreCase) &&
            bare.EndsWith(NodeApi.OpenAiPath, StringComparison.OrdinalIgnoreCase))
        {
            return bare[..^NodeApi.OpenAiPath.Length] + NodeApi.MagnitudePath;
        }

        return trimmed;
    }
}
