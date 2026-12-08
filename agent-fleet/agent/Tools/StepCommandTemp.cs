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

    /// <summary>The folder the per-command temp folders are made in, or null outside a plan run.</summary>
    public static string? Root => Scope.Current;

    /// <summary>Opens a fresh temp root for one plan run under the system temp folder; disposing it removes the root.</summary>
    public static IDisposable ForPlanRun() =>
        Open(Path.Combine(Path.GetTempPath(), "agentfleet-step-temp", Guid.NewGuid().ToString("N")));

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
        }
    }
}
