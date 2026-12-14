using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>Names, paths and checks for the model lab's training runs. Pure functions, so the tests need no WSL.</summary>
internal static class ModelLabTrainingPaths
{
    /// <summary>The WSL distro used when no setting names one.</summary>
    public const string DefaultDistro = "Ubuntu";

    /// <summary>The folder under the WSL home that holds the environment, the job folders and the models.</summary>
    public const string HomeFolder = "fleet-modellab";

    /// <summary>The training runner, relative to the source folder. It is the script that runs inside WSL.</summary>
    public const string ScriptRelativePath = "scripts/model-lab/train.py";

    /// <summary>The Windows program that runs Linux commands.</summary>
    public const string WslExecutable = "wsl.exe";

    private static readonly Regex DistroPattern = new(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,63}\z", RegexOptions.CultureInvariant);
    private static readonly Regex CustomBasePattern = new(@"^[A-Za-z0-9][A-Za-z0-9_.-]*/[A-Za-z0-9_.-]+\z", RegexOptions.CultureInvariant);
    private static readonly Regex NamePattern = new(@"^[a-z0-9][a-z0-9._-]{0,39}\z", RegexOptions.CultureInvariant);
    private static readonly Regex WindowsDrivePath = new(@"^[A-Za-z]:[\\/]", RegexOptions.CultureInvariant);

    /// <summary>True for a distro name WSL accepts in a -d argument.</summary>
    public static bool IsValidDistro(string? distro) => distro is not null && DistroPattern.IsMatch(distro);

    /// <summary>True for a Hugging Face style id such as owner/model, which the lab accepts beyond its list.</summary>
    public static bool IsCustomBaseId(string? id) => id is not null && CustomBasePattern.IsMatch(id);

    /// <summary>True for a lab job name: lowercase letters, digits, dots, hyphens and underscores, up to 40 characters.</summary>
    public static bool IsValidName(string? name) => name is not null && NamePattern.IsMatch(name);

    /// <summary>Joins Linux path parts with slashes. The first part keeps its leading slash; the others are trimmed.</summary>
    public static string Join(params string[] parts)
    {
        string result = parts[0].TrimEnd('/');
        foreach (string part in parts.Skip(1))
        {
            result += "/" + part.Trim('/');
        }

        return result;
    }

    /// <summary>The WSL path of a Windows path on a drive: a drive letter and backslashes become /mnt/&lt;letter&gt; and slashes.</summary>
    public static string WslPathOf(string windowsPath)
    {
        if (!WindowsDrivePath.IsMatch(windowsPath))
        {
            throw new ModelLabException(ModelLabFailure.Invalid, "The path must be on a local drive with a drive letter.");
        }

        string full = Path.GetFullPath(windowsPath);
        return "/mnt/" + char.ToLowerInvariant(full[0]) + full[2..].Replace('\\', '/');
    }

    /// <summary>The Windows network path of a Linux path inside a distro, through the \\wsl.localhost share.</summary>
    public static string UncOf(string distro, string linuxPath) => @"\\wsl.localhost\" + distro + linuxPath.Replace('/', '\\');
}
