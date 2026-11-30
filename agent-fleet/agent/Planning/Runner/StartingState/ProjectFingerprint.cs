using System.Security.Cryptography;
using System.Text;

namespace AgentFleet;

/// <summary>
/// A fingerprint of the project folder's files for the step stop check: one line per file with its relative path, length and
/// last write time, never its contents, so the check is one directory walk.
/// </summary>
internal static class ProjectFingerprint
{
    /// <summary>
    /// SHA-256 (upper case hex) of the sorted lines, or null when the folder is missing or a file cannot be read or disappears
    /// while the folder is walked. A null value must be treated as changed.
    /// </summary>
    public static string? Of(string? root)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            return null;
        }

        string full = Path.GetFullPath(root);
        var lines = new List<string>();
        try
        {
            // No file limit here: a cut-off list could miss a change beyond the cut.
            foreach (string file in FleetPlanContext.SnapshotFiles(full, int.MaxValue))
            {
                string relative = Path.GetRelativePath(full, file).Replace('\\', '/');
                if (UnlistedFileRules.IsFleetOrDependencyPath(relative))
                {
                    continue;
                }

                var info = new FileInfo(file);
                if (!info.Exists)
                {
                    return null;
                }

                // The length prefix keeps a path that contains the separator from being read as another line.
                lines.Add($"{relative.Length}:{relative}|{info.Length}|{info.LastWriteTimeUtc.Ticks}");
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        lines.Sort(StringComparer.Ordinal);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', lines))));
    }
}
