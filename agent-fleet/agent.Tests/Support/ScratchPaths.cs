namespace AgentFleet.Tests;

// Names for the scratch folders and files the tests create under the system temp path. Each name is unique to one call, so
// tests that run side by side never share a folder; the test that made it removes it when it is done.
internal static class ScratchPaths
{
    // A new, not yet created, path under the temp folder whose name starts with the given prefix.
    public static string Unique(string prefix = "") => Path.Combine(Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N"));

    // Git stores its objects read-only, and Windows does not delete read-only files, so the flag is cleared before a folder is removed.
    public static void ClearReadOnly(string root)
    {
        if (!Directory.Exists(root)) return;
        foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
    }

    public static void DeleteTree(string root)
    {
        ClearReadOnly(root);
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }

    /// <summary>
    /// The system temp folder, used by a test that only needs some folder that exists, such as a working directory for a
    /// call that never reads files from it. Naming it keeps the intent visible at the call site.
    /// </summary>
    public static string AnyExistingFolder => Path.GetTempPath();

    /// <summary>Writes the text to a file under <paramref name="root"/>, creating parent folders.</summary>
    /// <param name="root">The folder the relative path is under.</param>
    /// <param name="relative">The file path below the root; forward slashes are accepted.</param>
    /// <param name="text">The text to write.</param>
    /// <returns>The full path of the file.</returns>
    public static string WriteFile(string root, string relative, string text)
    {
        string path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    /// <summary>Writes the lines to a file under <paramref name="root"/>, creating parent folders.</summary>
    /// <param name="root">The folder the relative path is under.</param>
    /// <param name="relative">The file path below the root; forward slashes are accepted.</param>
    /// <param name="lines">The lines to write.</param>
    /// <returns>The full path of the file.</returns>
    public static string WriteLines(string root, string relative, IEnumerable<string> lines)
    {
        string path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllLines(path, lines);
        return path;
    }
}
