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

    /// <summary>Loads the config file, or writes the first-run config when there is none.</summary>
    /// <param name="configuration">The app configuration, read for the FLEET_CONFIG_PATH override and the seed values.</param>
    /// <param name="replaceFile">Moves a finished temporary file over the config file. The default is a plain move that overwrites the file.</param>
    public FleetConfigStore(IConfiguration configuration, Action<string, string>? replaceFile = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        _path = Path.GetFullPath(configuration["FLEET_CONFIG_PATH"] ?? Path.Combine(AppContext.BaseDirectory, "fleet.config.json"));
        _replaceFile = replaceFile ?? ((temporary, destination) => File.Move(temporary, destination, overwrite: true));
        _current = LoadOrSeed(configuration);
    }

    /// <summary>The config as last loaded or saved. Readers take it without a lock.</summary>
    public FleetConfig Current => _current;

    /// <summary>The full path of the config file this backend reads and writes.</summary>
    public string ConfigPath => _path;

    /// <summary>A short hash of the exact bytes currently saved on disk.</summary>
    public string Version => ReadVersion();

    /// <summary>True when this start created the file: a first run, which the web UI greets with its setup checklist.</summary>
    public bool Seeded { get; private set; }

    /// <summary>Saves the config unconditionally.</summary>
    /// <param name="config">The config to write.</param>
    /// <returns>The config as it was written, after normalizing.</returns>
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

    /// <summary>Changes one machine's context length and saves it, unless the caller's version is out of date.</summary>
    /// <param name="name">The machine's name in the config.</param>
    /// <param name="contextLength">The new length in tokens, or null to clear it. Must be between 2048 and 131072 when set.</param>
    /// <param name="ifVersion">The settings version the caller last read, or null to save regardless.</param>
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
                Nodes = [.. current.Nodes.Select(candidate => candidate.Name == name
                    ? candidate with { ContextLength = contextLength }
                    : candidate)]
            };
            if (!TrySave(updated, ifVersion, out FleetConfig saved, out string savedVersion))
            {
                return new(FleetContextPatchStatus.Conflict, null, savedVersion, FleetConfigResponses.VersionConflictReason);
            }

            return new(FleetContextPatchStatus.Updated, saved, savedVersion, null);
        }
    }

    /// <summary>Saves a new fleet mode and returns the config as written.</summary>
    /// <param name="mode">The mode name to store.</param>
    public FleetConfig UpdateMode(string mode)
    {
        lock (_writeLock)
        {
            return Save(_current with { Mode = mode });
        }
    }

    /// <summary>Turns plan mode on or off, saves the config and returns it as written.</summary>
    /// <param name="enabled">True to turn plan mode on.</param>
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
}
