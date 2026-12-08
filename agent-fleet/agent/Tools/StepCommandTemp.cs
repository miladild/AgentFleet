using System.Collections.Concurrent;
using System.Diagnostics;

namespace AgentFleet;

/// <summary>
/// The private temp folders of the commands the fleet starts on the hub for a model. A test a model wrote once deleted the folder of
/// its own temp file, which was the operating system's temp folder itself. While a scope is open every command gets a fresh folder of
/// its own as TEMP, TMP and TMPDIR (node's os.tmpdir() follows them), so such a delete only removes that folder. The folders live
/// under the system temp folder, never in the project, so they never show up as changed project files; each is removed after its
/// command, and the scope's folder when the scope ends. A plan run opens one scope for the whole run; a command started outside a
/// run (a chat tool call, a command tool from the Config panel) opens one of its own (see <see cref="ForCommand"/>).
/// </summary>
internal static class StepCommandTemp
{
    private static readonly AmbientScope<string> Scope = new();

    // The roots this process has open, so a sweep never removes one that is in use, however old it is.
    private static readonly ConcurrentDictionary<string, byte> OpenRoots = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>How long a root may sit untouched before a sweep counts it as left behind.</summary>
    internal static readonly TimeSpan StaleAge = TimeSpan.FromDays(1);

    /// <summary>The folder the per-command temp folders are made in, or null outside a plan run.</summary>
    public static string? Root => Scope.Current;

    /// <summary>The folder under the system temp folder that holds the roots of plan runs and of single commands.</summary>
    internal static string BaseFolder => Path.Combine(Path.GetTempPath(), "agentfleet-step-temp");

    /// <summary>Opens a fresh temp root for one plan run under the system temp folder; disposing it removes the root.</summary>
    public static IDisposable ForPlanRun() => Open(Path.Combine(BaseFolder, Guid.NewGuid().ToString("N")));

    /// <summary>
    /// Removes the roots under the base folder that were left behind: a root whose folder a running process still held when its
    /// run or command ended stays, and nothing else would ever remove it. Only folders untouched for longer than the age go, never
    /// one this process has open, and a folder that is still locked is skipped and tried again by the next sweep. Returns how many
    /// were removed.
    /// </summary>
    internal static int SweepStale(TimeSpan olderThan, string? baseFolder = null)
    {
        string folder = baseFolder ?? BaseFolder;
        DateTime cutoff = DateTime.UtcNow - olderThan;
        int removed = 0;
        try
        {
            if (!Directory.Exists(folder)) return 0;
            foreach (string root in Directory.EnumerateDirectories(folder))
            {
                string full = Path.GetFullPath(root);
                if (OpenRoots.ContainsKey(full) || Directory.GetLastWriteTimeUtc(full) > cutoff) continue;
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
    public static IDisposable ForCommand() => Root is null ? ForPlanRun() : NoScope.Instance;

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

    /// <summary>Makes the folder (created when missing) the temp root until the returned value is disposed, which removes it.</summary>
    internal static IDisposable Open(string root)
    {
        string full = Path.GetFullPath(root);
        Directory.CreateDirectory(full);
        OpenRoots[full] = 0;
        return new RootScope(Scope.Push(full), full);
    }

    /// <summary>Creates a fresh, empty temp folder for one command, or returns null when no plan run is in scope.</summary>
    internal static string? CreateCommandFolder()
    {
        if (Root is not { } root) return null;
        string folder = Path.Combine(root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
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
