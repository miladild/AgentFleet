using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// The rules for which project files the worker sync and tools may touch, and the small path and hash helpers shared by the worker workspace classes.
/// </summary>
internal static class WorkerPathRules
{
    /// <summary>Folders that are never synced or listed: build output, dependencies and tool caches.</summary>
    internal static readonly HashSet<string> SkippedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", "node_modules", "bin", "obj", ".next", "dist", "build", "out", ".venv", "venv",
        "__pycache__", ".idea", ".vs", "target", "coverage", "vendor", "TestResults", "playwright-report"
    };

    private static readonly HashSet<string> PrivateFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "copilot-instructions.md", "AGENTS.md", "CLAUDE.md", "fleet.config.json",
        ".npmrc", ".pypirc", ".netrc", ".git-credentials", ".gitconfig", "credentials", "secrets",
        "id_rsa", "id_ed25519", "id_ecdsa", "id_dsa", "authorized_keys", "known_hosts"
    };

    private static readonly Regex SecretEnvironmentFile = new(@"^\.env(?:\..*)?$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // Windows reserves these names, with or without an extension, trailing dots and spaces ignored.
    private static readonly Regex WindowsDeviceName = new(@"^(con|prn|aux|nul|com[1-9]|lpt[1-9])(\..*)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly HashSet<string> PrivateDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".ssh", ".aws", ".azure", ".gnupg", ".kube", "secrets", "credentials"
    };

    private static readonly HashSet<string> PrivateExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pem", ".key", ".p12", ".pfx", ".kdbx"
    };

    /// <summary>Tells whether a platform name is the Windows worker platform.</summary>
    internal static bool IsWindowsPlatform(string platform) => string.Equals(platform, "windows", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The one rule for what a frozen test file is: the project-relative path, compared as the worker's platform names it.
    /// </summary>
    internal static bool IsFrozenFile(string relative, IReadOnlyList<PlanFrozenTestFile> frozen, string platform) =>
        FrozenTestFiles.Contains(frozen, relative, IsWindowsPlatform(platform));

    /// <summary>Joins parts with a slash, keeping a leading slash on the first part.</summary>
    internal static string JoinRemote(params string[] parts)
    {
        string[] present = [.. parts.Where(part => !string.IsNullOrWhiteSpace(part))];
        if (present.Length == 0) return string.Empty;
        bool rooted = present[0].StartsWith("/", StringComparison.Ordinal);
        string joined = string.Join('/', present.Select(part => part.Trim('/')));
        return rooted ? "/" + joined : joined;
    }

    /// <summary>The folder part of a remote path.</summary>
    internal static string Parent(string path) => path.LastIndexOf('/') is int index && index > 0 ? path[..index] : "/";

    /// <summary>The part of a remote path below a root, or empty when it is not below it.</summary>
    internal static string RelativeRemote(string root, string path) => path.StartsWith(root.TrimEnd('/') + "/", StringComparison.Ordinal) ? path[(root.TrimEnd('/').Length + 1)..] : string.Empty;

    /// <summary>
    /// The part of a listed file's path below a root. Throws when it is empty: a file the walk found but cannot place under the root
    /// must stop a sync, not be treated as absent (which would look like a deletion).
    /// </summary>
    internal static string RequireRelative(string root, string path)
    {
        string relative = RelativeRemote(root, path);
        if (relative.Length == 0)
            throw new IOException("Worker listed a file outside the project folder; the sync stops rather than treat it as absent.");
        return relative;
    }

    /// <summary>
    /// The path of an entry in a folder the caller asked for. Built from the asked path and the entry's name: the server's canonical
    /// full name is the link target when the folder is reached through a link, so it is never used to build a path.
    /// </summary>
    internal static string ChildPath(string directory, string name) => directory.TrimEnd('/') + "/" + name;

    /// <summary>Replaces every character that is not safe in a folder name.</summary>
    internal static string SafePart(string value) => Regex.Replace(value, "[^A-Za-z0-9_-]", "_");

    /// <summary>
    /// Tells whether a project-relative path is a file the sync and the tools may touch: not in a skipped or private folder, and not a private or secret file.
    /// </summary>
    internal static bool AllowedRelative(string relative) => !string.IsNullOrWhiteSpace(relative) &&
        !relative.Split('/').Any(SkippedDirectories.Contains) && !relative.Split('/').Any(PrivateDirectories.Contains) &&
        !relative.Split('/').Any(PrivateFiles.Contains) &&
        !relative.Split('/').Any(part => SecretEnvironmentFile.IsMatch(part) || PrivateExtensions.Contains(Path.GetExtension(part))) &&
        !relative.Split('/').Any(IsWindowsDeviceName) && !relative.Split('/').Any(IsNameTheHubCannotHold);

    // A Linux worker can hold a file whose name has a backslash or a colon (a test that built a Windows path writes one file in the
    // project root with the whole path as its name). A Windows hub cannot hold that name as a project path, so it is never synced
    // and never counts as unsynced work. Staging used to refuse it and park the step as an environment fault on every retry.
    private static bool IsNameTheHubCannotHold(string part) => OperatingSystem.IsWindows() && part.AsSpan().IndexOfAny('\\', ':') >= 0;

    // A Linux worker can create a file called nul (a command ending "> nul" does), but a Windows hub cannot hold one: its path
    // resolves to the nul device, outside the project, and the whole sync failed with "Worker returned a path outside the
    // project" (measured on a worker: the step was parked as an environment fault). Such a file stays on the worker and is not
    // synced; nothing on the hub can depend on a file it cannot have.
    private static bool IsWindowsDeviceName(string part) => OperatingSystem.IsWindows() && WindowsDeviceName.IsMatch(part.TrimEnd(' ', '.'));

    /// <summary>Tells whether a relative path is plain, allowed and stays inside the project.</summary>
    internal static bool IsSafeRelative(string relative)
    {
        string normalized = relative.Replace('\\', '/');
        return AllowedRelative(normalized) && !Path.IsPathRooted(relative) &&
            !Regex.IsMatch(normalized, "^[A-Za-z]:") && !normalized.Contains('\0') &&
            !normalized.Split('/').Any(part => part is "" or "." or "..");
    }

    /// <summary>The upper-case SHA-256 of a hub file.</summary>
    internal static string HashFile(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Sha256Hex.Upper(stream);
    }

    /// <summary>The upper-case SHA-256 of some bytes.</summary>
    internal static string HashBytes(byte[] content) => Sha256Hex.Upper(content);
}
