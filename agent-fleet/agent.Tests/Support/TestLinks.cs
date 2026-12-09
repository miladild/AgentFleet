using System.Diagnostics;

namespace AgentFleet.Tests;

/// <summary>Makes folder links for tests that check a link is not followed.</summary>
internal static class TestLinks
{
    /// <summary>
    /// Makes a link to a folder: a symbolic link where this machine allows one, else a junction on Windows. Returns false when no
    /// link could be made, so the test has nothing to check.
    /// </summary>
    public static bool CreateDirectoryLink(string link, string target)
    {
        try
        {
            Directory.CreateSymbolicLink(link, target);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
        }

        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        // A junction needs no special privilege on Windows.
        using Process process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        process.StandardOutput.ReadToEnd();
        process.StandardError.ReadToEnd();
        process.WaitForExit();
        return process.ExitCode == 0;
    }
}
