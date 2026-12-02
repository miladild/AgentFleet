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
}
