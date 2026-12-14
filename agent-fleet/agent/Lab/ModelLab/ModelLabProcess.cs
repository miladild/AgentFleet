using System.Collections.Concurrent;
using System.Diagnostics;

namespace AgentFleet;

/// <summary>
/// A process the model lab started. Only the process itself is visible here, so a stop can end its tree and nothing else.
/// </summary>
internal interface ILabProcess
{
    /// <summary>Completes with the exit code once the process has ended and its output has been read.</summary>
    Task<int> Exited { get; }

    /// <summary>True once the process has ended.</summary>
    bool HasExited { get; }

    /// <summary>The last lines the process wrote to its standard output or error, oldest first.</summary>
    IReadOnlyList<string> RecentOutput();

    /// <summary>Ends the process and the processes it started. Does nothing once the process has ended.</summary>
    void KillTree();
}

/// <summary>Starts processes for the model lab. Tests replace it with a fake, so no benchmark runs in them.</summary>
internal interface ILabProcessLauncher
{
    /// <summary>Starts the process described by the start info. The arguments are an argument list, never a command string.</summary>
    ILabProcess Start(ProcessStartInfo startInfo);
}

/// <summary>Starts real processes, with their output read into a short tail.</summary>
internal sealed class SystemLabProcessLauncher : ILabProcessLauncher
{
    /// <inheritdoc />
    public ILabProcess Start(ProcessStartInfo startInfo)
    {
        startInfo.UseShellExecute = false;
        startInfo.CreateNoWindow = true;
        startInfo.RedirectStandardInput = true;
        startInfo.RedirectStandardOutput = true;
        startInfo.RedirectStandardError = true;
        RemoveModulePathForPowerShell(startInfo);
        Process process = Process.Start(startInfo) ?? throw new InvalidOperationException("The process did not start.");
        process.StandardInput.Close();
        return new SystemLabProcess(process);
    }

    /// <summary>
    /// A PowerShell child must not inherit PSModulePath from a PowerShell 7 parent: Windows PowerShell then looks for the
    /// modules of the other edition and cannot find its own commands (such as Get-FileHash). The variable is removed from
    /// the child's environment for every PowerShell the lab starts.
    /// </summary>
    internal static void RemoveModulePathForPowerShell(ProcessStartInfo startInfo)
    {
        string name = Path.GetFileNameWithoutExtension(startInfo.FileName ?? string.Empty);
        if (name.Equals("powershell", StringComparison.OrdinalIgnoreCase) || name.Equals("pwsh", StringComparison.OrdinalIgnoreCase))
        {
            startInfo.Environment.Remove("PSModulePath");
        }
    }
}

/// <summary>A real process: its exit, its output tail, and a stop that ends its tree.</summary>
internal sealed class SystemLabProcess : ILabProcess
{
    private const int KeptLines = 60;

    private readonly Process _process;
    private readonly ConcurrentQueue<string> _lines = new();
    private readonly TaskCompletionSource<int> _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Wraps a started process and begins reading its output.</summary>
    public SystemLabProcess(Process process)
    {
        _process = process;
        process.EnableRaisingEvents = true;
        process.OutputDataReceived += (_, args) => Keep(args.Data);
        process.ErrorDataReceived += (_, args) => Keep(args.Data);
        process.Exited += (_, _) => Finish();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        // The process may have ended before the handler was attached.
        if (process.HasExited) Finish();
    }

    /// <inheritdoc />
    public Task<int> Exited => _exited.Task;

    /// <inheritdoc />
    public bool HasExited => _process.HasExited;

    /// <inheritdoc />
    public IReadOnlyList<string> RecentOutput() => [.. _lines];

    /// <inheritdoc />
    public void KillTree()
    {
        try
        {
            if (!_process.HasExited) _process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // The process ended between the check and the kill.
        }
    }

    private void Finish()
    {
        _process.WaitForExit();
        _exited.TrySetResult(_process.ExitCode);
    }

    private void Keep(string? line)
    {
        if (line is null) return;
        _lines.Enqueue(line);
        while (_lines.Count > KeptLines && _lines.TryDequeue(out _))
        {
        }
    }
}
