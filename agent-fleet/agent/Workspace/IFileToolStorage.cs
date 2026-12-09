namespace AgentFleet;

/// <summary>One entry of a folder as the file tools see it: its name, its full path, and whether it is a folder or a link.</summary>
internal sealed record FileToolEntry(string Name, string FullPath, bool IsDirectory, bool IsLink);

/// <summary>
/// Where the file tools read and write: the hub's own disk or a worker's staged project. <see cref="FileTools"/> holds the tool
/// behaviour and the reply text; an implementation only reaches files, resolves paths under its own safety rules and says how a
/// reply names a path and a machine.
/// </summary>
internal interface IFileToolStorage
{
    /// <summary>The words added after a path or a count to say which machine a reply is about: empty on the hub.</summary>
    string Place { get; }

    /// <summary>
    /// Whether the file system names files without regard to case, so that "a.txt" and "A.txt" are one file. A rename that
    /// changes only the case of a name is then the file meeting itself, not a file in the way.
    /// </summary>
    bool NamesIgnoreCase { get; }

    /// <summary>
    /// Turns a tool path into the path this storage reads. A null or blank path is the project folder. A path the storage may not
    /// reach throws (a worker refuses one outside its project or through a link).
    /// </summary>
    string Resolve(string? path);

    /// <summary>How a reply names a path: the hub shows the path it resolved, a worker the path the model gave.</summary>
    string Show(string? given, string resolved);

    /// <summary>The refusal to give when a write or an edit to this path is not allowed (a frozen test file), or null.</summary>
    string? RefuseChange(string path);

    /// <summary>
    /// The refusal to give when a move or a delete takes this path away, or null: a path that names a frozen test file is refused,
    /// and so is one that holds a frozen file, since moving or deleting it would carry that file away. A move's destination is
    /// checked with <see cref="RefuseChange"/> (the file it would replace) or, for a folder, with this check on the new path.
    /// </summary>
    string? RefuseRemoval(string path);

    /// <summary>Notes that a tool ran, for the storage's own log.</summary>
    void Audit(string tool);

    /// <summary>Holds the storage for one asynchronous tool call, so its file operations do not interleave with others.</summary>
    Task<IDisposable> EnterAsync(CancellationToken cancellationToken);

    /// <summary>Holds the storage for one synchronous tool call (listing or searching).</summary>
    IDisposable Enter();

    /// <summary>Tells whether a file (not a folder) exists at a resolved path.</summary>
    bool FileExists(string resolved);

    /// <summary>Tells whether a folder exists at a resolved path.</summary>
    bool DirectoryExists(string resolved);

    /// <summary>Reads a file's exact bytes, or null when it does not exist.</summary>
    Task<byte[]?> ReadBytesAsync(string resolved, CancellationToken cancellationToken);

    /// <summary>Writes a file's exact bytes, creating its folders first.</summary>
    Task WriteBytesAsync(string resolved, byte[] contents, CancellationToken cancellationToken);

    /// <summary>
    /// Moves or renames a file or a folder, creating the destination's folders first. With <paramref name="replaceFile"/> an
    /// existing file at the destination is replaced; the caller has checked it is a file. A failure throws an
    /// <see cref="IOException"/> or an <see cref="UnauthorizedAccessException"/>.
    /// </summary>
    void Move(string from, string to, bool replaceFile);

    /// <summary>
    /// Deletes a file, or a folder the caller has found empty (never one with contents). A failure throws an
    /// <see cref="IOException"/> or an <see cref="UnauthorizedAccessException"/>.
    /// </summary>
    void Delete(string resolved, bool isDirectory);

    /// <summary>The entries of a folder, without "." and "..", or null when the folder cannot be read.</summary>
    IReadOnlyList<FileToolEntry>? List(string directory);

    /// <summary>A file's bytes when it is no larger than <paramref name="maxBytes"/>, or null when it is larger or cannot be read.</summary>
    byte[]? ReadSmallFile(string file, long maxBytes);

    /// <summary>The path of a file below a folder, with forward slashes.</summary>
    string Relative(string root, string file);

    /// <summary>
    /// Tells whether a file found while walking below <paramref name="root"/> may be listed and searched: never a secret or private
    /// file, nor one in a dependency or build folder.
    /// </summary>
    bool IsVisible(string root, string file);
}
