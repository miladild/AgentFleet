using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Microsoft.Win32;

namespace AgentFleet;

/// <summary>The result of one short command run inside a WSL distro: its exit code and its standard output.</summary>
internal sealed record LabWslResult(int ExitCode, string Output);

/// <summary>The free bytes on the drive that holds the distro's virtual disk and on the drive that holds the lab folder. Null when a drive cannot be read.</summary>
internal sealed record LabDiskSpace(long? DistroDriveFreeBytes, long? LabDriveFreeBytes);

/// <summary>Runs short commands inside a WSL distro. Each call is an argument list; nothing is joined into a command string.</summary>
internal interface ILabWsl
{
    /// <summary>Runs the command with the arguments inside the distro and waits for it to end.</summary>
    Task<LabWslResult> RunAsync(string distro, IReadOnlyList<string> arguments, CancellationToken ct);

    /// <summary>Reads the free space on the drive that holds the distro and on the drive that holds the lab folder.</summary>
    Task<LabDiskSpace> DiskSpaceAsync(string distro, string labFolder, CancellationToken ct);
}

/// <summary>Reads and writes files inside a WSL distro through their Windows network path.</summary>
internal interface ILabWslFiles
{
    /// <summary>True when a file exists at the Linux path inside the distro.</summary>
    bool FileExists(string distro, string linuxPath);

    /// <summary>Reads a UTF-8 text file at the Linux path inside the distro.</summary>
    string ReadAllText(string distro, string linuxPath);

    /// <summary>Writes a UTF-8 text file at the Linux path inside the distro, replacing any file there.</summary>
    void WriteAllText(string distro, string linuxPath, string text);

    /// <summary>Creates a folder and its parents at the Linux path inside the distro.</summary>
    void CreateDirectory(string distro, string linuxPath);

    /// <summary>Deletes a folder and everything in it at the Linux path inside the distro. Does nothing when it is missing.</summary>
    void DeleteDirectory(string distro, string linuxPath);
}

/// <summary>Runs wsl.exe with an argument list and captures its output.</summary>
internal sealed class SystemLabWsl : ILabWsl
{
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(2);
    private const string LxssKey = @"Software\Microsoft\Windows\CurrentVersion\Lxss";

    /// <inheritdoc />
    public async Task<LabWslResult> RunAsync(string distro, IReadOnlyList<string> arguments, CancellationToken ct)
    {
        var startInfo = new ProcessStartInfo(ModelLabTrainingPaths.WslExecutable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string argument in new[] { "-d", distro, "--" }.Concat(arguments))
        {
            startInfo.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(startInfo) ?? throw new InvalidOperationException("wsl.exe did not start.");
        process.StandardInput.Close();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Limit);
        using CancellationTokenRegistration stop = limit.Token.Register(() => EndTree(process));
        Task<string> output = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        Task<string> errors = process.StandardError.ReadToEndAsync(CancellationToken.None);
        await process.WaitForExitAsync(CancellationToken.None);
        await errors;
        return new LabWslResult(process.ExitCode, await output);
    }

    /// <inheritdoc />
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public Task<LabDiskSpace> DiskSpaceAsync(string distro, string labFolder, CancellationToken ct) =>
        Task.FromResult(new LabDiskSpace(FreeBytesOf(DistroFolder(distro)), FreeBytesOf(labFolder)));

    // The folder WSL keeps the distro's virtual disk in, from the distro's registry entry. Null when the distro is not registered.
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static string? DistroFolder(string distro)
    {
        using RegistryKey? lxss = Registry.CurrentUser.OpenSubKey(LxssKey);
        if (lxss is null) return null;
        foreach (string name in lxss.GetSubKeyNames())
        {
            using RegistryKey? entry = lxss.OpenSubKey(name);
            if (entry?.GetValue("DistributionName") is not string registered || !string.Equals(registered, distro, StringComparison.Ordinal)) continue;
            string? basePath = entry.GetValue("BasePath") as string;
            return basePath?.StartsWith(@"\\?\", StringComparison.Ordinal) == true ? basePath[4..] : basePath;
        }

        return null;
    }

    // The free bytes of the drive a local folder is on. A path that cannot be read gives null.
    private static long? FreeBytesOf(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return null;
        try
        {
            string root = Path.GetPathRoot(Path.GetFullPath(folder)) ?? string.Empty;
            return root.Length == 0 ? null : new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    private static void EndTree(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // The process ended first.
        }
    }
}

/// <summary>Reads and writes files in a WSL distro through the \\wsl.localhost network share.</summary>
internal sealed class SystemLabWslFiles : ILabWslFiles
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <inheritdoc />
    public bool FileExists(string distro, string linuxPath) => File.Exists(ModelLabTrainingPaths.UncOf(distro, linuxPath));

    /// <inheritdoc />
    public string ReadAllText(string distro, string linuxPath) => File.ReadAllText(ModelLabTrainingPaths.UncOf(distro, linuxPath), Encoding.UTF8);

    /// <inheritdoc />
    public void WriteAllText(string distro, string linuxPath, string text) =>
        File.WriteAllText(ModelLabTrainingPaths.UncOf(distro, linuxPath), text, Utf8);

    /// <inheritdoc />
    public void CreateDirectory(string distro, string linuxPath) => Directory.CreateDirectory(ModelLabTrainingPaths.UncOf(distro, linuxPath));

    /// <inheritdoc />
    public void DeleteDirectory(string distro, string linuxPath)
    {
        string path = ModelLabTrainingPaths.UncOf(distro, linuxPath);
        if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
    }
}
