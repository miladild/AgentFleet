
namespace AgentFleet;

/// <summary>
/// The disk work of a step baseline: reading a blob and checking its bytes against its name, and writing a file so that a reader
/// never sees half of it. The callers hold the store's lock.
/// </summary>
internal static class StepBaselineFiles
{
    /// <summary>The folder under a step baseline that holds the content blobs, each named by its SHA-256.</summary>
    internal const string BlobsFolder = "blobs";

    /// <summary>
    /// Reads a stored blob. Returns its bytes only when they hash to the name the blob is stored under; null when the blob is
    /// missing, reached through a link, or altered.
    /// </summary>
    internal static byte[]? ReadBlob(string directory, string folder, string sha)
    {
        string path = Path.Combine(folder, BlobsFolder, sha);
        if (!File.Exists(path) || LinkedPaths.HasLinkedPathComponent(directory, path))
        {
            return null;
        }

        byte[] bytes = File.ReadAllBytes(path);
        return Sha256Hex.Upper(bytes) == sha ? bytes : null;
    }
}
