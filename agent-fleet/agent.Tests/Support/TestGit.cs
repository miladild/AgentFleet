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
}
