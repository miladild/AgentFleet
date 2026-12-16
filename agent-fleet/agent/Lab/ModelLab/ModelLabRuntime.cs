using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>The default pins a training environment is built from: the Unsloth, unsloth_zoo and llama.cpp versions.</summary>
internal sealed record ModelLabRuntimePins(string Unsloth, string UnslothZoo, string LlamaCppTag);

/// <summary>
/// Reads the pins file (scripts/model-lab/runtime.json). The same format is kept inside each environment folder, recording the
/// pins that environment was built from. Every value is a version name, since it can become a folder name.
/// </summary>
internal static class ModelLabRuntimeManifest
{
    private static readonly Regex VersionName = new(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,39}\z", RegexOptions.CultureInvariant);

    /// <summary>True for a version name: letters, digits, dots, hyphens and underscores, up to 40 characters.</summary>
    public static bool IsVersionName(string? text) => text is not null && VersionName.IsMatch(text);

    /// <summary>The pins in a manifest's text. Throws <see cref="InvalidDataException"/> when the text is not JSON or a pin is missing.</summary>
    public static ModelLabRuntimePins Parse(string json)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException("The runtime manifest must be a JSON object.");
            }

            return new ModelLabRuntimePins(PinOf(root, "unsloth"), PinOf(root, "unsloth_zoo"), PinOf(root, "llama_cpp_tag"));
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("The runtime manifest is not valid JSON.", exception);
        }
    }

    /// <summary>The pins in the manifest of a folder, or null when the folder is null or holds no readable manifest.</summary>
    public static ModelLabRuntimePins? ReadFolder(string? folder)
    {
        if (folder is null) return null;
        string path = Path.Combine(folder, ModelLabTrainerFiles.ManifestFile);
        try
        {
            return File.Exists(path) ? Parse(File.ReadAllText(path)) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    private static string PinOf(JsonElement root, string name)
    {
        string? value = root.TryGetProperty(name, out JsonElement pin) && pin.ValueKind == JsonValueKind.String ? pin.GetString() : null;
        return IsVersionName(value) ? value! : throw new InvalidDataException($"The runtime manifest needs a version for {name}.");
    }
}

/// <summary>The states a training environment can be in.</summary>
internal static class ModelLabRuntimeStates
{
    /// <summary>No environment is set up in WSL.</summary>
    public const string Missing = "missing";

    /// <summary>A new environment is being built beside the current one. Set by the update job while it runs.</summary>
    public const string Installing = "installing";

    /// <summary>The current environment is in place and its Python runs.</summary>
    public const string Ready = "ready";

    /// <summary>The current environment link is there, but its Python cannot be run.</summary>
    public const string Broken = "broken";
}

/// <summary>
/// The training environment as the probe found it in WSL: its state, the versions it was built from (null when unknown), the
/// previous version kept for rollback, and the Python the runner uses (a WSL path, set only when ready).
/// </summary>
internal sealed record ModelLabRuntimeStatus(
    string State,
    string? UnslothVersion,
    string? UnslothZooVersion,
    string? LlamaCppTag,
    string? PreviousVersion,
    string? PythonWslPath);

/// <summary>The environment state as the API answers it, with the default pins from the manifest.</summary>
internal sealed record ModelLabRuntimeView(
    string State,
    string? UnslothVersion,
    string? UnslothZooVersion,
    string? LlamaCppTag,
    string? PreviousVersion,
    ModelLabRuntimePins? Defaults)
{
    /// <summary>The API view of a probed status, with the default pins that a new environment would use.</summary>
    public static ModelLabRuntimeView Of(ModelLabRuntimeStatus status, ModelLabRuntimePins? defaults) => new(
        status.State, status.UnslothVersion, status.UnslothZooVersion, status.LlamaCppTag, status.PreviousVersion, defaults);
}

/// <summary>
/// Reads the training environment's state inside WSL. The lab home keeps environments as <c>envs/&lt;version&gt;</c> folders:
/// <c>envs/current</c> is a link to the one training uses, and <c>envs/previous</c> a link to the one before it (for rollback).
/// Before those folders existed, the environment was one <c>venv</c> folder; it is still used as it is, with its versions unknown.
/// </summary>
internal sealed class ModelLabRuntimeProbe
{
    /// <summary>The folder under the lab home that holds the environments.</summary>
    public const string EnvsFolder = "envs";

    /// <summary>The link to the environment training uses.</summary>
    public const string CurrentLink = "current";

    /// <summary>The link to the environment before the current one.</summary>
    public const string PreviousLink = "previous";

    /// <summary>The single environment folder from before versioned environments.</summary>
    public const string LegacyFolder = "venv";

    /// <summary>The target a link to the legacy venv holds: the venv folder beside the envs folder.</summary>
    public const string LegacyLinkTarget = "../" + LegacyFolder;

    /// <summary>The file an environment folder keeps: the pins it was built from, in the manifest's format.</summary>
    public const string RecordFile = "runtime.json";

    private readonly ILabWsl _wsl;
    private readonly ILabWslFiles _files;

    /// <summary>Creates the probe over the WSL seams.</summary>
    public ModelLabRuntimeProbe(ILabWsl wsl, ILabWslFiles files)
    {
        _wsl = wsl;
        _files = files;
    }

    /// <summary>Probes the environment under a WSL home folder. It never reports installing: the update job sets that while it runs.</summary>
    public async Task<ModelLabRuntimeStatus> ProbeAsync(string distro, string home, CancellationToken ct)
    {
        string labHome = ModelLabTrainingPaths.Join(home, ModelLabTrainingPaths.HomeFolder);
        string envs = ModelLabTrainingPaths.Join(labHome, EnvsFolder);
        string? previousName = await LinkNameAsync(distro, ModelLabTrainingPaths.Join(envs, PreviousLink), ct);
        string? previousVersion = ModelLabRuntimeManifest.IsVersionName(previousName) ? previousName : null;

        string? currentName = await LinkNameAsync(distro, ModelLabTrainingPaths.Join(envs, CurrentLink), ct);
        if (currentName is not null)
        {
            return await CurrentAsync(distro, envs, currentName, previousVersion, ct);
        }

        string legacyPython = ModelLabTrainingPaths.Join(labHome, LegacyFolder, "bin", "python");
        return await IsExecutableAsync(distro, legacyPython, ct)
            ? new ModelLabRuntimeStatus(ModelLabRuntimeStates.Ready, null, null, null, null, legacyPython)
            : new ModelLabRuntimeStatus(ModelLabRuntimeStates.Missing, null, null, null, null, null);
    }

    // The link is there: its Python must run, and its folder's record names the versions.
    private async Task<ModelLabRuntimeStatus> CurrentAsync(string distro, string envs, string currentName, string? previousVersion, CancellationToken ct)
    {
        string python = ModelLabTrainingPaths.Join(envs, CurrentLink, "bin", "python");
        if (!await IsExecutableAsync(distro, python, ct))
        {
            return new ModelLabRuntimeStatus(ModelLabRuntimeStates.Broken, null, null, null, previousVersion, null);
        }

        // The legacy venv is linked too; its folder name is not a version, so its versions stay unknown.
        string? version = currentName != LegacyFolder && ModelLabRuntimeManifest.IsVersionName(currentName) ? currentName : null;
        ModelLabRuntimePins? pins = version is null ? null : ReadRecord(distro, ModelLabTrainingPaths.Join(envs, version, RecordFile));
        return new ModelLabRuntimeStatus(
            ModelLabRuntimeStates.Ready,
            pins?.Unsloth ?? version,
            pins?.UnslothZoo,
            pins?.LlamaCppTag,
            previousVersion,
            python);
    }

    /// <summary>
    /// The target a symbolic link holds, as written in the link (a version such as 2026.12.9, or ../venv for the legacy venv).
    /// Null when the path is not a link.
    /// </summary>
    public async Task<string?> ReadLinkAsync(string distro, string path, CancellationToken ct)
    {
        LabWslResult result = await _wsl.RunAsync(distro, ["readlink", path], ct);
        string target = result.Output.Trim();
        return result.ExitCode == 0 && target.Length > 0 ? target : null;
    }

    /// <summary>
    /// The name a link target stands for: the legacy venv for its link target, and otherwise the target as written, so only a
    /// version name is taken as a version. Null for no target.
    /// </summary>
    public static string? NameOfTarget(string? target) => target == LegacyLinkTarget ? LegacyFolder : target;

    // The name a link stands for. Null when the path is not a link.
    private async Task<string?> LinkNameAsync(string distro, string path, CancellationToken ct) =>
        NameOfTarget(await ReadLinkAsync(distro, path, ct));

    /// <summary>True when the path is an executable file inside the distro (a Python that can run).</summary>
    public async Task<bool> IsExecutableAsync(string distro, string path, CancellationToken ct)
    {
        LabWslResult result = await _wsl.RunAsync(distro, ["test", "-x", path], ct);
        return result.ExitCode == 0;
    }

    // An environment whose record cannot be read keeps its state; only its versions stay unknown.
    private ModelLabRuntimePins? ReadRecord(string distro, string path)
    {
        try
        {
            return _files.FileExists(distro, path) ? ModelLabRuntimeManifest.Parse(_files.ReadAllText(distro, path)) : null;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException)
        {
            return null;
        }
    }
}
