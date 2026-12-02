using System.Diagnostics;

namespace AgentFleet.Tests;

// Git commands the tests run to build the repositories they test against.
internal static class TestGit
{
    // A virus scanner can hold a freshly written git object for a moment ("Permission denied" while writing .git/objects),
    // so that one failure is tried again, as the restore tests do.
    internal static string Run(string directory, params string[] arguments)
    {
        string error = string.Empty;
        for (int attempt = 1; attempt <= 5; attempt++)
        {
            var start = new ProcessStartInfo("git")
            {
                WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true,
                UseShellExecute = false, CreateNoWindow = true
            };
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add("user.name=test");
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add("user.email=test@localhost");
            foreach (string argument in arguments) start.ArgumentList.Add(argument);
            using Process process = Process.Start(start)!;
            Task<string> errorText = process.StandardError.ReadToEndAsync();
            string output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            error = errorText.Result;
            if (process.ExitCode == 0) return output;
            if (!error.Contains("Permission denied", StringComparison.OrdinalIgnoreCase)) break;
            Thread.Sleep(200 * attempt);
        }

        Assert.Fail($"git {string.Join(' ', arguments)} failed: {error}");
        return string.Empty;
    }

    /// <summary>Creates the folder if needed and turns it into an empty git repository.</summary>
    /// <param name="folder">The folder to make into a repository.</param>
    internal static void Init(string folder)
    {
        Directory.CreateDirectory(folder);
        Run(folder, "init", "-q");
    }

    /// <summary>Commits everything in the folder as one commit, then clears the read-only flag git sets on its objects so the folder can be removed later.</summary>
    /// <param name="folder">The repository folder to commit.</param>
    /// <param name="message">The commit message.</param>
    internal static void CommitAll(string folder, string message = "baseline")
    {
        Run(folder, "add", "-A");
        Run(folder, "commit", "-q", "-m", message);
        ScratchPaths.ClearReadOnly(folder);
    }

    /// <summary>Runs a shell command the way the restore tests do, so the runner's git probes see the real repository.</summary>
    /// <param name="command">The command line to run.</param>
    /// <param name="directory">The working folder, or null for the current directory.</param>
    /// <param name="cancellationToken">Stops waiting for the command.</param>
    /// <returns>The exit code, stdout and stderr in one text block.</returns>
    internal static async Task<string> RunShellAsync(string command, string? directory, CancellationToken cancellationToken)
    {
        var start = OperatingSystem.IsWindows()
            ? new ProcessStartInfo("cmd.exe", $"/c {command}")
            : new ProcessStartInfo("/bin/sh", ["-c", command]);
        start.WorkingDirectory = directory ?? Environment.CurrentDirectory;
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        using Process process = Process.Start(start)!;
        string stdout = await process.StandardOutput.ReadToEndAsync(cancellationToken);
        string stderr = await process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        return $"Exit code: {process.ExitCode}\n--- stdout ---\n{stdout}\n--- stderr ---\n{stderr}";
    }
}
