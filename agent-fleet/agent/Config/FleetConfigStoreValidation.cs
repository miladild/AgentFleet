using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// The validation side of the config store: the checks a fleet config must pass before it is loaded or saved.
/// Each check throws on the first problem it finds, so the groups run in a fixed order and the first message
/// shown is always the same for the same bad file.
/// </summary>
internal sealed partial class FleetConfigStore
{
    private static void Validate(FleetConfig config)
    {
        ValidateTextNodePresent(config);
        ValidateNodes(config);
        ValidateRoles(config);
        ValidateMcpServers(config);
        ValidateCustomTools(config);
        ValidateGeneralSettings(config);
    }

    private static void ValidateTextNodePresent(FleetConfig config)
    {
        if (config.Nodes.Count == 0 || config.Nodes.All(node => node.Vision))
        {
            throw new InvalidOperationException(
                "fleet.config.json needs at least one text node (a node that is not a vision node).");
        }
    }

    private static void ValidateNodes(FleetConfig config)
    {
        var seenNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (FleetNodeConfig node in config.Nodes)
        {
            ValidateNodeName(node, seenNames);
            ValidateNodeUrl(node);
            ValidateNodeModel(node);
            ValidateNodeOptions(node);
            ValidateNodeWorkspace(node);
            ValidateNodeTier(node);
        }
    }

    private static void ValidateNodeName(FleetNodeConfig node, HashSet<string> seenNames)
    {
        if (!NodeNamePattern.IsMatch(node.Name))
        {
            throw new InvalidOperationException(
                $"Node name '{node.Name}' is invalid - use 1 to 32 lowercase letters, digits or hyphens, starting with a letter or digit.");
        }

        if (!seenNames.Add(node.Name))
        {
            throw new InvalidOperationException($"Node name '{node.Name}' is used more than once.");
        }
    }

    private static void ValidateNodeUrl(FleetNodeConfig node)
    {
        if (!Uri.TryCreate(node.Url, UriKind.Absolute, out Uri? uri) || uri.Scheme is not ("http" or "https"))
        {
            throw new InvalidOperationException($"Node '{node.Name}' has an invalid URL: '{node.Url}'.");
        }

        if (NodeApi.IsMagnitude(node.Api))
        {
            if (!NodeApi.IsMagnitudeAddress(uri) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.UserInfo))
            {
                throw new InvalidOperationException(
                    $"Node '{node.Name}' has the URL '{node.Url}', which must be the Magnitude server's address with /inference/v1 at the end, for example http://192.0.2.20:10100/inference/v1.");
            }

            return;
        }

        if (!string.Equals(uri.AbsolutePath.TrimEnd('/'), NodeApi.OpenAiPath, StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.UserInfo))
        {
            throw new InvalidOperationException(
                $"Node '{node.Name}' has the URL '{node.Url}', which must be the machine's address with /v1 at the end, for example http://192.0.2.20:11434/v1.");
        }
    }

    private static void ValidateNodeModel(FleetNodeConfig node)
    {
        if (string.IsNullOrWhiteSpace(node.Model))
        {
            throw new InvalidOperationException($"Node '{node.Name}' must have a model.");
        }

        if (node.ContextLength is < 2048 or > 1_048_576)
        {
            throw new InvalidOperationException($"Node '{node.Name}' has contextLength {node.ContextLength}: use 2048 to 1048576 tokens, or leave it out for the default.");
        }

        if (node.AttemptMinutes is { } attemptMinutes && !PlanLimitRanges.AttemptMinutes.Contains(attemptMinutes))
        {
            throw new InvalidOperationException(
                $"Node '{node.Name}' has attemptMinutes {attemptMinutes}: use {PlanLimitRanges.AttemptMinutes.Min} to {PlanLimitRanges.AttemptMinutes.Max} minutes, or leave it out for the fleet-wide limit.");
        }

        if (node.FreeGraphicsMemoryMiB is < 256 or > 1_048_576)
        {
            throw new InvalidOperationException(
                $"Node '{node.Name}' has freeGraphicsMemoryMiB {node.FreeGraphicsMemoryMiB}: use 256 to 1048576 MiB, or leave it out for the general rule.");
        }

        if (node.Api is not null && !NodeApi.All.Contains(node.Api))
        {
            throw new InvalidOperationException($"Node '{node.Name}' has api '{node.Api}': it must be ollama (the default), openai, magnitude, junie or strata.");
        }
    }

    private static void ValidateNodeOptions(FleetNodeConfig node)
    {
        if (!AgentStylePrompt.IsValid(node.Caveman))
        {
            throw new InvalidOperationException($"Node '{node.Name}' has caveman '{node.Caveman}': choose off, lite, full, or ultra.");
        }

        if (node.Thinking is not (null or NodeThinking.Off or NodeThinking.Model))
        {
            throw new InvalidOperationException($"Node '{node.Name}' has thinking '{node.Thinking}': choose off (the default) or model.");
        }

        if (node.VisionMode is not null)
        {
            if (!node.Vision)
            {
                throw new InvalidOperationException($"Node '{node.Name}' is not a vision node, so visionMode does not apply to it: remove it.");
            }

            if (!NodeVisionMode.IsKnown(node.VisionMode))
            {
                throw new InvalidOperationException($"Node '{node.Name}' has visionMode '{node.VisionMode}': choose {NodeVisionMode.Choices}.");
            }
        }

        if (node.OllamaUpdate?.Problem(node.Name) is { } updateProblem)
        {
            throw new InvalidOperationException(updateProblem);
        }

        if (!AgentStylePrompt.IsValid(node.Ponytail))
        {
            throw new InvalidOperationException($"Node '{node.Name}' has ponytail '{node.Ponytail}': choose off, lite, full, or ultra.");
        }
    }

    private static void ValidateNodeWorkspace(FleetNodeConfig node)
    {
        if (node.Workspace is not { } workspace)
        {
            return;
        }

        if (node.Vision || string.Equals(node.Name, "hub", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Node '{node.Name}' cannot host a worker plan workspace; configure a non-hub text worker instead.");
        }

        if (string.IsNullOrWhiteSpace(workspace.Host) || workspace.Host.Contains('/') || workspace.Host.Contains('@') ||
            string.IsNullOrWhiteSpace(workspace.User) || string.IsNullOrWhiteSpace(workspace.KeyPath) ||
            !workspace.HostKey.StartsWith("SHA256:", StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(workspace.Root) || workspace.Port is < 1 or > 65535 ||
            workspace.Platform is not ("linux" or "windows"))
        {
            throw new InvalidOperationException(
                $"Node '{node.Name}' workspace needs a host, dedicated low-privilege SSH user, key path, pinned SHA256 host key, absolute root, platform (linux/windows), and valid port.");
        }

        bool absoluteRoot = workspace.Platform == "linux"
            ? workspace.Root.StartsWith("/", StringComparison.Ordinal)
            : Regex.IsMatch(workspace.Root, "^(?:/[A-Za-z]:/|[A-Za-z]:/)");
        if (!absoluteRoot)
        {
            throw new InvalidOperationException($"Node '{node.Name}' workspace root must be an absolute {workspace.Platform} path.");
        }
    }

    private static void ValidateNodeTier(FleetNodeConfig node)
    {
        if (!node.Vision && !FleetTiers.All.Contains(node.Tier!, StringComparer.Ordinal))
        {
            throw new InvalidOperationException(
                $"Node '{node.Name}' has tier '{node.Tier}' - it must be one of: {string.Join(", ", FleetTiers.All)}.");
        }
    }

    private static void ValidateRoles(FleetConfig config)
    {
        // Null or missing is the default writer (FleetPlanConfig.DefaultTestWriter); "auto" and "step" are words, anything else a node.
        if (config.Plan?.TestWriterNode is { } writer && !TestWriterChoice.IsWord(writer) &&
            !config.Nodes.Any(node => node.Name == writer && !node.Vision))
        {
            throw new InvalidOperationException(
                $"plan.testWriterNode '{writer}' must be \"{TestWriterChoice.AutoWord}\", \"{TestWriterChoice.StepWord}\" or the name of a configured non-vision node.");
        }

        int fallbackCount = config.Nodes.Count(node => node.Fallback);
        if (fallbackCount != 1)
        {
            throw new InvalidOperationException(
                $"Exactly one node must be the fallback, found {fallbackCount}.");
        }
    }

    private static void ValidateMcpServers(FleetConfig config)
    {
        foreach ((string serverName, FleetMcpServerConfig server) in config.McpServerMap)
        {
            if (!NodeNamePattern.IsMatch(serverName))
            {
                throw new InvalidOperationException(
                    $"MCP server name '{serverName}' is invalid - use 1 to 32 lowercase letters, digits or hyphens, starting with a letter or digit.");
            }

            if (server.Type == "stdio")
            {
                if (string.IsNullOrWhiteSpace(server.Command))
                {
                    throw new InvalidOperationException($"MCP server '{serverName}' is type stdio, so it needs a command.");
                }
            }
            else if (server.Type == "http")
            {
                // A ${env:...} placeholder is expanded later, so only check plain URLs here.
                if (string.IsNullOrWhiteSpace(server.Url) ||
                    (!server.Url.Contains("${env:", StringComparison.Ordinal) &&
                     (!Uri.TryCreate(server.Url, UriKind.Absolute, out Uri? mcpUri) || mcpUri.Scheme is not ("http" or "https"))))
                {
                    throw new InvalidOperationException($"MCP server '{serverName}' is type http, so it needs an absolute http(s) url.");
                }
            }
            else
            {
                throw new InvalidOperationException(
                    $"MCP server '{serverName}' has type '{server.Type}' - it must be stdio or http.");
            }
        }
    }

    private static void ValidateCustomTools(FleetConfig config)
    {
        foreach ((string toolName, FleetCustomToolConfig tool) in config.CustomToolMap)
        {
            CustomToolSpec.Validate(toolName, tool);
        }
    }

    private static void ValidateGeneralSettings(FleetConfig config)
    {
        if (NoticeAddress.Problem(config.NotifyUrl) is { } notifyProblem)
        {
            throw new InvalidOperationException(notifyProblem);
        }

        if (config.History?.DeleteAfterDays is < 0 or > FleetConfig.MaxHistoryDays)
        {
            throw new InvalidOperationException(
                $"history.deleteAfterDays must be between 0 (keep everything) and {FleetConfig.MaxHistoryDays}.");
        }

        if (config.Limits?.Problem() is { } limitsProblem)
        {
            throw new InvalidOperationException(limitsProblem);
        }

        if (string.IsNullOrWhiteSpace(config.TriageModel))
        {
            throw new InvalidOperationException("triageModel must not be empty.");
        }

        if (!string.Equals(config.Mode, "conservative", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(config.Mode, "aggressive", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("mode must be 'conservative' or 'aggressive'.");
        }
    }
}
