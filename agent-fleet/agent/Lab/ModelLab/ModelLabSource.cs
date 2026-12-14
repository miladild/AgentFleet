using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>The lab's source folder setting: the Fleet source checkout that holds scripts/ and bench/. Null when not set.</summary>
internal sealed record ModelLabSourceSettings(string? SourceDir);

/// <summary>
/// The Fleet source checkout the comparisons run from. It is chosen on the page and saved in the lab's data folder. Saving
/// checks that the folder exists and holds the candidate script; the task list is read from its bench/tasks folder.
/// </summary>
internal sealed class ModelLabSource
{
    /// <summary>The script a comparison runs, relative to the source folder.</summary>
    public const string ScriptRelativePath = "scripts/Test-CandidateModel.ps1";

    private const string TasksRelativePath = "bench/tasks";
    private const string TaskFile = "task.json";
    private static readonly Regex SafeTaskId = new(@"^[a-z0-9][a-z0-9-]{0,80}\z", RegexOptions.CultureInvariant);
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    private readonly string _settingsPath;
    private readonly Func<string, bool> _isNetworkDrive;
    private readonly object _gate = new();

    /// <summary>Opens the setting at a file path. The file is created when the folder is first saved.</summary>
    /// <param name="settingsPath">The settings file in the lab folder.</param>
    /// <param name="isNetworkDrive">Tells whether a drive root (such as C:\) is a mapped network drive. Tests pass a fixed answer.</param>
    public ModelLabSource(string settingsPath, Func<string, bool>? isNetworkDrive = null)
    {
        _settingsPath = settingsPath;
        _isNetworkDrive = isNetworkDrive ?? IsMappedNetworkDrive;
    }

    /// <summary>The lab folder the settings file is in. Training checks the free space on its drive.</summary>
    public string LabFolder => Path.GetDirectoryName(Path.GetFullPath(_settingsPath)) ?? string.Empty;

    /// <summary>The saved setting.</summary>
    public ModelLabSourceSettings Read()
    {
        lock (_gate)
        {
            return new ModelLabSourceSettings(SavedFolder());
        }
    }

    /// <summary>Checks a folder and saves it. The folder must exist and hold the candidate script.</summary>
    public ModelLabSourceSettings Save(string? sourceDir)
    {
        if (string.IsNullOrWhiteSpace(sourceDir))
        {
            throw new ModelLabException(ModelLabFailure.Invalid, "sourceDir is required.");
        }

        string folder = CheckedFolder(sourceDir);
        if (!Directory.Exists(folder))
        {
            throw new ModelLabException(ModelLabFailure.Invalid, "That folder does not exist.");
        }

        if (!File.Exists(ScriptOf(folder)))
        {
            throw new ModelLabException(ModelLabFailure.Invalid, $"That folder does not hold {ScriptRelativePath}. Choose the Fleet source checkout.");
        }

        lock (_gate)
        {
            AtomicFile.WriteAllText(_settingsPath, JsonSerializer.Serialize(new ModelLabSourceSettings(folder), Options), new AtomicWrite(Flush: true, Retries: 2));
        }

        return new ModelLabSourceSettings(folder);
    }

    /// <summary>
    /// Checks a folder path: it must be a full path on a drive of this computer. A network share (\\server\share or //server/share),
    /// a mapped network drive and a relative path are refused with a message. The same check runs when the saved value is read.
    /// </summary>
    internal string CheckedFolder(string text)
    {
        string trimmed = text.Trim();
        if (IsShareText(trimmed))
        {
            throw new ModelLabException(ModelLabFailure.Invalid, "Use a folder on this computer, not a network share (\\\\server\\share).");
        }

        if (!Path.IsPathFullyQualified(trimmed))
        {
            throw new ModelLabException(ModelLabFailure.Invalid, "Give the full path of the folder, starting with its drive letter, such as C:\\Fleet.");
        }

        string folder;
        try
        {
            folder = Path.GetFullPath(trimmed);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new ModelLabException(ModelLabFailure.Invalid, "That is not a folder path.");
        }

        if (IsShareText(folder))
        {
            throw new ModelLabException(ModelLabFailure.Invalid, "Use a folder on this computer, not a network share (\\\\server\\share).");
        }

        string root = Path.GetPathRoot(folder) ?? string.Empty;
        if (root.Length > 0 && _isNetworkDrive(root))
        {
            throw new ModelLabException(ModelLabFailure.Invalid, "That folder is on a mapped network drive. Use a folder on this computer.");
        }

        return folder;
    }

    /// <summary>The saved folder, checked again: it must still hold the candidate script. Refused with a message when it does not.</summary>
    public string RequireSourceDir()
    {
        string folder = SavedFolder() ?? throw new ModelLabException(ModelLabFailure.Invalid, "Set the Fleet source folder on this page first.");
        if (!File.Exists(ScriptOf(folder)))
        {
            throw new ModelLabException(ModelLabFailure.Invalid, $"The saved source folder no longer holds {ScriptRelativePath}. Choose it again.");
        }

        return folder;
    }

    /// <summary>The task ids in the saved source folder, sorted.</summary>
    public IReadOnlyList<string> TaskIds() => TaskIds(RequireSourceDir());

    /// <summary>The task ids in a source folder: each folder under bench/tasks that holds a task.json, sorted.</summary>
    public IReadOnlyList<string> TaskIds(string sourceDir)
    {
        string root = Path.Combine(sourceDir, TasksRelativePath);
        if (!Directory.Exists(root))
        {
            throw new ModelLabException(ModelLabFailure.Invalid, "The source folder has no bench/tasks folder.");
        }

        return [.. Directory.GetDirectories(root)
            .Where(folder => File.Exists(Path.Combine(folder, TaskFile)))
            .Select(folder => Path.GetFileName(folder))
            .Where(id => !string.IsNullOrEmpty(id) && SafeTaskId.IsMatch(id))
            .Select(id => id!)
            .Order(StringComparer.Ordinal)];
    }

    private string? SavedFolder()
    {
        if (!File.Exists(_settingsPath)) return null;
        ModelLabSourceSettings? saved = JsonSerializer.Deserialize<ModelLabSourceSettings>(File.ReadAllText(_settingsPath, Encoding.UTF8), Options);
        return string.IsNullOrWhiteSpace(saved?.SourceDir) ? null : CheckedFolder(saved.SourceDir);
    }

    // A UNC share in either slash form, or the extended-length form, which is never a folder on this computer's drives.
    private static bool IsShareText(string text) =>
        text.StartsWith(@"\\", StringComparison.Ordinal) || text.StartsWith("//", StringComparison.Ordinal);

    // A drive that Windows reports as a network drive. A drive that cannot be read is not treated as a network drive.
    private static bool IsMappedNetworkDrive(string root)
    {
        try
        {
            return new DriveInfo(root).DriveType == DriveType.Network;
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string ScriptOf(string folder) => Path.Combine(folder, ScriptRelativePath.Replace('/', Path.DirectorySeparatorChar));
}
