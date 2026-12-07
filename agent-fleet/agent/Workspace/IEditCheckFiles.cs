namespace AgentFleet;

/// <summary>
/// The worker's files as the edit check sees them. Paths are the model's own spelling; <see cref="Canonical"/> gives one key
/// per file, so "src\\a.ts" and "./src/a.ts" count as one file.
/// </summary>
internal interface IEditCheckFiles
{
    /// <summary>The file's bytes, or null when it does not exist.</summary>
    Task<byte[]?> ReadBytesAsync(string path, CancellationToken cancellationToken);

    /// <summary>Writes the bytes as they are, or deletes the file when they are null.</summary>
    Task WriteBytesAsync(string path, byte[]? contents, CancellationToken cancellationToken);

    /// <summary>The key for a file, the same for every spelling of its path.</summary>
    string Canonical(string path);
}
