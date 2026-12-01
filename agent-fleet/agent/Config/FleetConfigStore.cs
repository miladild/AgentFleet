using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// Loads and persists FleetConfig to a JSON file next to the running exe
/// (AppContext.BaseDirectory/fleet.config.json - dev bin folder, or wherever the
/// backend is published to - deliberately not inside anything a "dotnet publish"
/// redeploy would overwrite, same convention as sessions/ and logs/).
///
/// First run writes a minimal single-machine config (one local Ollama node). Add more
/// machines from the web UI's Config panel, by editing the file, or with the setup
/// scripts. After that first write the file is the sole source of truth.
/// </summary>
internal sealed partial class FleetConfigStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        // Property names in the file are read without regard to case, so "AllowedHosts" and "allowedHosts" are the same.
        PropertyNameCaseInsensitive = true
    };

    private static readonly Regex NodeNamePattern = new("^[a-z0-9][a-z0-9-]{0,31}$", RegexOptions.Compiled);

    private readonly string _path;
    private readonly Action<string, string> _replaceFile;

    // Writers take this lock; readers never do. Almost every request reads the config (mode, plan
    // mode, tools), and a disk write that stalls - a slow disk, or antivirus scanning the file -
    // must not be able to freeze them.
    private readonly object _writeLock = new();
    private volatile FleetConfig _current;

    public FleetConfigStore(IConfiguration configuration, Action<string, string>? replaceFile = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        _path = Path.GetFullPath(configuration["FLEET_CONFIG_PATH"] ?? Path.Combine(AppContext.BaseDirectory, "fleet.config.json"));
        _replaceFile = replaceFile ?? ((temporary, destination) => File.Move(temporary, destination, overwrite: true));
        _current = LoadOrSeed(configuration);
    }

    public FleetConfig Current => _current;

    /// <summary>A short hash of the exact bytes currently saved on disk.</summary>
    public string Version => ReadVersion();

    /// <summary>True when this start created the file: a first run, which the web UI greets with its setup checklist.</summary>
    public bool Seeded { get; private set; }

    public FleetConfig Save(FleetConfig config)
    {
        if (!TrySave(config, null, out FleetConfig saved, out _))
        {
            throw new InvalidOperationException("The configuration could not be saved.");
        }

        return saved;
    }

    /// <summary>Saves only if the caller's version still matches the current file.</summary>
    public bool TrySave(FleetConfig config, string? ifVersion, out FleetConfig saved, out string currentVersion)
    {
        lock (_writeLock)
        {
            currentVersion = ReadVersion();
            if (ifVersion is not null && !string.Equals(ifVersion, currentVersion, StringComparison.Ordinal))
            {
                saved = _current;
                return false;
            }

            if (!FleetChatApprovalConfig.IsValidMode(config.ChatApprovals?.Mode))
            {
                throw new InvalidOperationException(FleetChatApprovalConfig.InvalidModeMessage);
            }

            FleetConfig prepared = Prepare(config);
            WriteAtomically(prepared);
            _current = prepared;
            saved = prepared;
            currentVersion = ReadVersion();
            return true;
        }
    }

    public FleetContextPatchResult PatchNodeContext(string name, int? contextLength, string? ifVersion)
    {
        lock (_writeLock)
        {
            FleetConfig current = _current;
            FleetNodeConfig? node = current.Nodes.FirstOrDefault(candidate => candidate.Name == name);
            if (node is null)
            {
                return new(FleetContextPatchStatus.NotFound, null, ReadVersion(), null);
            }

            string version = ReadVersion();
            if (ifVersion is not null && !string.Equals(ifVersion, version, StringComparison.Ordinal))
            {
                return new(FleetContextPatchStatus.Conflict, null, version, FleetConfigResponses.VersionConflictReason);
            }

            if (contextLength is < 2048 or > 131072)
            {
                return new(FleetContextPatchStatus.InvalidContextLength, null, version, "contextLength must be between 2048 and 131072 tokens, or null.");
            }

            FleetConfig updated = current with
            {
                Nodes = current.Nodes.Select(candidate => candidate.Name == name
                    ? candidate with { ContextLength = contextLength }
                    : candidate).ToList()
            };
            if (!TrySave(updated, ifVersion, out FleetConfig saved, out string savedVersion))
            {
                return new(FleetContextPatchStatus.Conflict, null, savedVersion, FleetConfigResponses.VersionConflictReason);
            }

            return new(FleetContextPatchStatus.Updated, saved, savedVersion, null);
        }
    }

    public FleetConfig UpdateMode(string mode)
    {
        lock (_writeLock)
        {
            return Save(_current with { Mode = mode });
        }
    }

    public FleetConfig UpdatePlanMode(bool enabled)
    {
        lock (_writeLock)
        {
            return Save(_current with { PlanModeEnabled = enabled });
        }
    }

    private FleetConfig LoadOrSeed(IConfiguration configuration)
    {
        if (File.Exists(_path))
        {
            return Prepare(ReadConfigFile());
        }

        FleetConfig prepared = Prepare(SeededConfig(configuration));
        File.WriteAllText(_path, JsonSerializer.Serialize(prepared, SerializerOptions));
        Seeded = true;
        return prepared;
    }

    private FleetConfig ReadConfigFile()
    {
        FleetConfig? loaded;
        try
        {
            string text = File.ReadAllText(_path);
            loaded = JsonSerializer.Deserialize<FleetConfig>(text, SerializerOptions);
        }
        catch (JsonException exception)
        {
            throw new InvalidOperationException($"{_path} exists but is not valid JSON.", exception);
        }

        if (loaded is null)
        {
            throw new InvalidOperationException($"{_path} exists but parsed to null.");
        }

        return loaded;
    }

    // One local node and nothing machine-specific: the file is created so it can be
    // edited, and any further machines are added by whoever owns this deployment.
    private static FleetConfig SeededConfig(IConfiguration configuration) => new(
            TriageModel: configuration["TRIAGE_OLLAMA_MODEL"] ?? "llama3.2:latest",
            Mode: "conservative",
            PlanModeEnabled: false,
            Nodes:
            [
                new FleetNodeConfig(
                    "hub",
                    configuration["HUB_OLLAMA_URL"] ?? "http://127.0.0.1:11434/v1",
                    configuration["HUB_OLLAMA_MODEL"] ?? "qwen2.5-coder:7b",
                    "this machine: coding, tools and fallback",
                    Tier: FleetTiers.Heavy,
                    Fallback: true)
            ],
            Tools: new Dictionary<string, FleetToolConfig>(StringComparer.Ordinal)
            {
                ["run_sandboxed_code"] = new FleetToolConfig(true),
                ["read_file"] = new FleetToolConfig(true),
                ["write_file"] = new FleetToolConfig(true),
                ["edit_file"] = new FleetToolConfig(true),
                ["list_directory"] = new FleetToolConfig(true),
                ["find_files"] = new FleetToolConfig(true),
                ["search_files"] = new FleetToolConfig(true),
                ["run_git_command"] = new FleetToolConfig(true),
                ["run_command"] = new FleetToolConfig(true),
                ["web_search"] = new FleetToolConfig(true),
                ["web_fetch"] = new FleetToolConfig(true),
                ["project_overview"] = new FleetToolConfig(true),
                ["move_file"] = new FleetToolConfig(true),
                ["delete_file"] = new FleetToolConfig(true),
                ["http_request"] = new FleetToolConfig(true)
            });

    // Another process can hold the file open for a moment after a save, for example a virus scanner. Allowing its read,
    // write and delete access keeps that from failing the read; only a process that refuses reads still blocks it.
    private string ReadVersion()
    {
        using FileStream file = new(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(file)).ToLowerInvariant()[..16];
    }

    private void WriteAtomically(FleetConfig config)
    {
        string directory = Path.GetDirectoryName(_path)!;
        string temporary = Path.Combine(directory, $".{Path.GetFileName(_path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(config, SerializerOptions));
            if (File.Exists(_path))
            {
                string timestamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
                File.Copy(_path, $"{_path}.{timestamp}.bak", overwrite: true);
                PruneBackups(directory);
            }

            _replaceFile(temporary, _path);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private void PruneBackups(string directory)
    {
        foreach (string oldBackup in Directory.EnumerateFiles(directory, $"{Path.GetFileName(_path)}.*.bak")
                     .OrderByDescending(path => Path.GetFileName(path), StringComparer.Ordinal)
                     .Skip(10))
        {
            File.Delete(oldBackup);
        }
    }

    private static FleetConfig Prepare(FleetConfig config)
    {
        FleetConfig normalized = Normalize(config);
        Validate(normalized);
        return normalized;
    }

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
        nodes
            .Select(node => NormalizeNodeFields(node) with
            {
                Tier = node.Vision ? null : string.IsNullOrWhiteSpace(node.Tier) ? FleetTiers.Standard : node.Tier.Trim().ToLowerInvariant(),
                Fallback = !node.Vision && node.Fallback
            })
            .ToList();

    private static FleetNodeConfig NormalizeNodeFields(FleetNodeConfig node) => node with
    {
        Url = NormalizeUrl(node.Url),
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

    private static IReadOnlyDictionary<string, FleetToolConfig> NormalizeTools(IReadOnlyDictionary<string, FleetToolConfig> tools) =>
        CanonicalToolKeys(tools).ToDictionary(
            pair => pair.Key,
            pair => pair.Key == "webFetch" ? NormalizeWebFetchTool(pair.Value) : pair.Value,
            StringComparer.Ordinal);

    private static FleetToolConfig NormalizeWebFetchTool(FleetToolConfig tool) => tool with
    {
        Enabled = true,
        AllowedInternalHosts = WebFetchPolicy.NormalizeAllowedInternalHosts(tool.AllowedInternalHosts),
        AllowedHosts = tool.AllowedHosts is null ? null : WebFetchPolicy.NormalizeAllowedHosts(tool.AllowedHosts)
    };

    // People write the address Ollama prints ("http://host:11434"), but the backend talks to its
    // OpenAI-compatible endpoint under /v1. Adding it here means a node added by hand, from the
    // Config panel or by a script cannot stop the backend from starting over a missing suffix.
    internal static string NormalizeUrl(string url)
    {
        string trimmed = (url ?? string.Empty).Trim();
        return Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri) &&
               uri.Scheme is "http" or "https" &&
               uri.AbsolutePath is "" or "/"
            ? trimmed.TrimEnd('/') + "/v1"
            : trimmed;
    }
}

internal enum FleetContextPatchStatus
{
    Updated,
    NotFound,
    Conflict,
    InvalidContextLength
}

internal sealed record FleetContextPatchResult(
    FleetContextPatchStatus Status,
    FleetConfig? Config,
    string Version,
    string? Reason);
