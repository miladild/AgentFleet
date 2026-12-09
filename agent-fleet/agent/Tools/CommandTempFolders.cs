using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;

namespace AgentFleet;

/// <summary>
/// The private temp folders of the commands the fleet starts on the hub for a model. A test a model wrote once deleted the folder of
/// its own temp file, which was the operating system's temp folder itself. While a scope is open every command gets a fresh folder of
/// its own as TEMP, TMP and TMPDIR (node's os.tmpdir() follows them), so such a delete only removes that folder. The folders live
/// under the system temp folder, never in the project, so they never show up as changed project files; each is removed after its
/// command, and the scope's folder when the scope ends. A plan run opens one scope for the whole run; a command started outside a
/// run (a chat tool call, a command tool from the Config panel) opens one of its own (see <see cref="ForCommand"/>).
/// </summary>
internal static class CommandTempFolders
{
    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private static readonly AmbientScope<string> Scope = new();

    // The roots this process has open, so a sweep never removes one that is in use, however old it is.
    private static readonly ConcurrentDictionary<string, byte> OpenRoots = new(StringComparer.OrdinalIgnoreCase);

    // The base folder this process uses in place of the default one, or null for the default (see UseBaseFolder).
    private static string? _baseFolderOverride;

    /// <summary>How long a root may sit untouched before a sweep counts it as left behind.</summary>
    internal static readonly TimeSpan StaleAge = TimeSpan.FromDays(1);

    /// <summary>
    /// The file in each root that names the process that opened it: the process id on the first line and the process start
    /// time on the second. A sweep in another process leaves the root alone while that process still runs.
    /// </summary>
    internal const string OwnerMarkerName = ".owner";

    /// <summary>The folder the per-command temp folders are made in, or null when no scope is open.</summary>
    public static string? Root => Scope.Current;

    /// <summary>The folder under the system temp folder that holds the roots of plan runs and of single commands by default.</summary>
    internal static string DefaultBaseFolder => Path.Combine(Path.GetTempPath(), "agentfleet-step-temp");

    /// <summary>The folder that holds the roots of plan runs and of single commands in this process.</summary>
    internal static string BaseFolder => Volatile.Read(ref _baseFolderOverride) ?? DefaultBaseFolder;

    /// <summary>
    /// Makes this process keep its roots in another base folder, and sweep only that one. A test run uses it, so it never fills
    /// or sweeps the base folder of a backend that runs on the same machine.
    /// </summary>
    internal static void UseBaseFolder(string folder) => Volatile.Write(ref _baseFolderOverride, Path.GetFullPath(folder));

    /// <summary>
    /// Opens a fresh temp root under the base folder, for a plan run or for a single command (see <see cref="ForCommand"/>);
    /// disposing it removes the root. Throws IOException or
    /// UnauthorizedAccessException when the base folder is a link or, on Linux and macOS, cannot be made private to this user.
    /// </summary>
    public static IDisposable ForRun() => Open(Path.Combine(PrepareBaseFolder(BaseFolder), Guid.NewGuid().ToString("N")));

    /// <summary>
    /// Removes the roots under the base folder that were left behind: a root whose folder a running process still held when its
    /// run or command ended stays, and nothing else would ever remove it. Only folders untouched for longer than the age go. Never
    /// removed: a root this process has open, a root whose owning process (named in its marker) still runs, and a link. A folder
    /// that is still locked is skipped and tried again by the next sweep. A base folder that is a link is not swept at all: in a
    /// shared temp folder someone else could have pointed it anywhere. Returns how many were removed.
    /// </summary>
    internal static int SweepStale(TimeSpan olderThan, string? baseFolder = null)
    {
        DateTime cutoff = DateTime.UtcNow - olderThan;
        int removed = 0;
        try
        {
            string folder = Path.GetFullPath(baseFolder ?? BaseFolder);
            if (!Directory.Exists(folder) || IsLink(folder)) return 0;
            foreach (string root in Directory.EnumerateDirectories(folder))
            {
                string full = Path.GetFullPath(root);
                if (OpenRoots.ContainsKey(full) || IsLink(full) || Directory.GetLastWriteTimeUtc(full) > cutoff || OwnerIsRunning(full)) continue;
                Remove(full);
                if (!Directory.Exists(full)) removed++;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Best effort: the base folder itself could not be read; the next sweep tries again.
        }

        return removed;
    }

    /// <summary>
    /// Opens a fresh temp root for one command started outside a plan run; inside a run the run's root stays and disposing the
    /// returned value does nothing. Throws IOException or UnauthorizedAccessException when the root cannot be made.
    /// </summary>
    public static IDisposable ForCommand() => Root is null ? ForRun() : NoScope.Instance;

    /// <summary>
    /// Runs a command runner with a temp root in scope (see <see cref="ForCommand"/>), so the commands it starts on the hub get a
    /// temp folder of their own outside a plan run too. When the root cannot be made nothing runs and the error is returned.
    /// </summary>
    internal static async Task<string> RunInScopeAsync(Func<Task<string>> run)
    {
        IDisposable scope;
        try
        {
            scope = ForCommand();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return FolderFailure(exception);
        }

        using (scope)
        {
            return await run();
        }
    }

    /// <summary>The reply for a command that was not run because its temp folder could not be made.</summary>
    internal static string FolderFailure(Exception exception) =>
        $"Error: the command was not run because its temp folder could not be created: {exception.Message}";

    /// <summary>
    /// Makes the folder (created when missing) the temp root until the returned value is disposed, which removes it. The root gets
    /// a marker that names this process. Throws IOException when the root is a link.
    /// </summary>
    internal static IDisposable Open(string root)
    {
        string full = Path.GetFullPath(root);
        Directory.CreateDirectory(full);
        if (IsLink(full)) throw new IOException($"The temp folder {full} is a link, so it was not used.");
        WriteOwnerMarker(full);
        OpenRoots[full] = 0;
        return new RootScope(Scope.Push(full), full);
    }

    /// <summary>
    /// Creates a fresh, empty temp folder for one command, or returns null when no scope is open. A root that a command
    /// removed is made again, with its marker.
    /// </summary>
    internal static string? CreateCommandFolder()
    {
        if (Root is not { } root) return null;
        if (!File.Exists(Path.Combine(root, OwnerMarkerName)))
        {
            Directory.CreateDirectory(root);
            WriteOwnerMarker(root);
        }

        string folder = Path.Combine(root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }

    /// <summary>
    /// Makes the base folder ready for a new root and returns its full path. A base folder that is a link is refused: in a shared
    /// temp folder another user could have put it there. On Linux and macOS the folder is made, or set, readable and writable by
    /// this user only; setting that fails on a folder another user owns, so such a folder is refused too.
    /// </summary>
    internal static string PrepareBaseFolder(string baseFolder)
    {
        string full = Path.GetFullPath(baseFolder);
        if (Directory.Exists(full) && IsLink(full)) throw LinkRefusal(full);
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(full);
        }
        else
        {
            Directory.CreateDirectory(full, OwnerOnly);
            if (IsLink(full)) throw LinkRefusal(full);
            File.SetUnixFileMode(full, OwnerOnly);
        }

        // Checked again after the folder exists, in case a link was put in its place in between.
        if (IsLink(full)) throw LinkRefusal(full);
        return full;
    }

    /// <summary>Whether the process named in a root's marker still runs. A root without a readable marker has no owner.</summary>
    internal static bool OwnerIsRunning(string root)
    {
        string[] lines;
        try
        {
            lines = File.ReadAllLines(Path.Combine(root, OwnerMarkerName));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        if (lines.Length < 2 || !int.TryParse(lines[0], NumberStyles.None, CultureInfo.InvariantCulture, out int processId)) return false;
        if (!DateTime.TryParse(lines[1], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime started)) return false;
        try
        {
            using Process process = Process.GetProcessById(processId);
            // The same id on a process that started at another time is another process: the owner ended and the id was reused.
            return Math.Abs((process.StartTime.ToUniversalTime() - started.ToUniversalTime()).TotalSeconds) < 2;
        }
        catch (ArgumentException)
        {
            return false; // No process has that id now.
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            return true; // A process with that id exists but cannot be read (another user's): keep the root rather than guess.
        }
    }

    /// <summary>Points the process's temp variables at the folder.</summary>
    internal static void Apply(ProcessStartInfo startInfo, string folder)
    {
        startInfo.Environment["TEMP"] = folder;
        startInfo.Environment["TMP"] = folder;
        startInfo.Environment["TMPDIR"] = folder;
    }

    /// <summary>Removes a temp folder and what is in it. A file a process still holds keeps it; that is left for the run's end.</summary>
    internal static void Remove(string folder)
    {
        try
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Best effort: a process the command left running may still hold a file.
        }
    }

    private static void WriteOwnerMarker(string root)
    {
        using Process self = Process.GetCurrentProcess();
        File.WriteAllLines(Path.Combine(root, OwnerMarkerName),
            [Environment.ProcessId.ToString(CultureInfo.InvariantCulture), self.StartTime.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)]);
    }

    private static bool IsLink(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    private static IOException LinkRefusal(string folder) =>
        new($"The temp base folder {folder} is a link, so no command temp folder was made in it.");

    private sealed class NoScope : IDisposable
    {
        public static readonly NoScope Instance = new();

        public void Dispose()
        {
        }
    }

    private sealed class RootScope(IDisposable scope, string root) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            scope.Dispose();
            Remove(root);
            OpenRoots.TryRemove(root, out _);
        }
    }
}
