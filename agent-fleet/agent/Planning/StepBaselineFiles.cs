using System.Security.Cryptography;

namespace AgentFleet;

/// <summary>
/// The disk work of a step baseline: reading a blob and checking its bytes against its name, and writing a file so that a reader
/// never sees half of it. The callers hold the store's lock.
/// </summary>
internal static class StepBaselineFiles
{
    internal const string BlobsFolder = "blobs";

    internal static byte[]? ReadBlob(string directory, string folder, string sha)
    {
        string path = Path.Combine(folder, BlobsFolder, sha);
        if (!File.Exists(path) || LinkedPaths.HasLinkedPathComponent(directory, path))
        {
            return null;
        }

        byte[] bytes = File.ReadAllBytes(path);
        return Convert.ToHexString(SHA256.HashData(bytes)) == sha ? bytes : null;
    }

    // Writes beside the target, then moves it over the target, so a reader sees the old file or the new one, never half of one.
    internal static void WriteAtomically(string path, byte[] bytes)
    {
        string temporary = path + ".tmp";
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try
        {
            File.WriteAllBytes(temporary, bytes);
            File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }

            throw;
        }
    }
}
