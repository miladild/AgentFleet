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
}
