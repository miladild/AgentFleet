namespace AgentFleet.Tests;

/// <summary>
/// How a scratch folder is removed when its owner is disposed. Each test class keeps the teardown it had before, so none
/// of them starts ignoring a failed delete it used to report.
/// </summary>
internal enum ScratchTeardown
{
    /// <summary>Deletes the folder and lets any failure surface, including a folder that is already gone.</summary>
    Strict,

    /// <summary>Deletes the folder only when it still exists, so a folder the test already removed is not an error.</summary>
    IfExists,

    /// <summary>Deletes the folder and ignores an IO error, for folders another process may still hold open.</summary>
    Tolerant,

    /// <summary>Deletes the folder and ignores IO and access-denied errors, for folders that hold files marked read-only.</summary>
    TolerantOrDenied,

    /// <summary>
    /// Clears the read-only flag on every file, then deletes the folder only when it still exists. For folders that hold a
    /// git repository: git marks its object files read-only, which a plain recursive delete refuses on Windows.
    /// </summary>
    ClearReadOnly,

    /// <summary>
    /// Closes the pooled SQLite connections to every database file in the folder, then deletes the folder like
    /// <see cref="Strict"/>. For folders that hold a context database: a pooled connection keeps its file open after the
    /// store is no longer used, and Windows refuses to delete a folder that holds an open file.
    /// </summary>
    ReleaseDatabases,
}

/// <summary>
/// A folder under the system temp path that a test owns. The folder is created when the scratch folder is built, and
/// <see cref="Dispose"/> removes it with the teardown the owner asked for. Hold it in a field and call Dispose from the
/// owner's Dispose, or declare it with <c>using</c> inside a test body.
/// </summary>
internal sealed class ScratchFolder : IDisposable
{
    private readonly ScratchTeardown _teardown;

    /// <summary>Creates a new, empty folder whose name starts with <paramref name="prefix"/>.</summary>
    /// <param name="prefix">The start of the folder name; a unique suffix is added.</param>
    /// <param name="teardown">How the folder is removed on Dispose.</param>
    public ScratchFolder(string prefix, ScratchTeardown teardown = ScratchTeardown.Strict)
    {
        _teardown = teardown;
        Path = ScratchPaths.Unique(prefix);
        Directory.CreateDirectory(Path);
    }

    /// <summary>The full path of the folder.</summary>
    public string Path { get; }

    /// <summary>Joins the parts onto the folder path.</summary>
    /// <param name="parts">The path segments below the folder.</param>
    /// <returns>The combined path.</returns>
    public string Combine(params string[] parts) => System.IO.Path.Combine(new[] { Path }.Concat(parts).ToArray());

    /// <summary>Writes the text to a file under the folder, creating parent folders.</summary>
    /// <param name="relative">The file path below the folder; forward slashes are accepted.</param>
    /// <param name="text">The text to write.</param>
    /// <returns>The full path of the file.</returns>
    public string WriteFile(string relative, string text) => ScratchPaths.WriteFile(Path, relative, text);

    /// <summary>Removes the folder with the teardown this instance was built with.</summary>
    public void Dispose()
    {
        switch (_teardown)
        {
            case ScratchTeardown.Strict:
                Directory.Delete(Path, recursive: true);
                break;
            case ScratchTeardown.IfExists:
                if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true);
                break;
            case ScratchTeardown.Tolerant:
                try { Directory.Delete(Path, recursive: true); }
                catch (IOException) { }
                break;
            case ScratchTeardown.ClearReadOnly:
                ScratchPaths.DeleteTree(Path);
                break;
            case ScratchTeardown.ReleaseDatabases:
                ContextDatabasePool.Release(Path);
                Directory.Delete(Path, recursive: true);
                break;
            case ScratchTeardown.TolerantOrDenied:
                try { Directory.Delete(Path, recursive: true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                break;
        }
    }

    /// <summary>Lets the scratch folder be passed straight to any call that takes the folder path.</summary>
    /// <param name="folder">The scratch folder.</param>
    public static implicit operator string(ScratchFolder folder) => folder.Path;

    /// <summary>Reads as the folder path when it is put into a string concatenation or an interpolation.</summary>
    /// <returns>The full path of the folder.</returns>
    public override string ToString() => Path;
}
