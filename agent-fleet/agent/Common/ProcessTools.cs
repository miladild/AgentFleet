using System.Diagnostics;
using System.Text;

namespace AgentFleet;

/// <summary>Shared process helpers: ending a whole process tree and building start settings for a plain program run.</summary>
internal static class ProcessTools
{
    /// <summary>Ends a process and everything it started. A process that already exited is not an error.</summary>
    /// <param name="process">The process to end.</param>
    public static void KillTree(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception)
        {
            // Already gone.
        }
    }

    /// <summary>Builds start settings for a program run with its output redirected and no window shown.</summary>
    /// <param name="fileName">The program to start.</param>
    /// <param name="arguments">Arguments passed one by one, so none of them is split or quoted by the shell.</param>
    /// <param name="workingDirectory">The folder to start in; null or blank keeps the current folder.</param>
    /// <returns>The start settings, ready to be passed to a process.</returns>
    public static ProcessStartInfo NewStartInfo(string fileName, IEnumerable<string> arguments, string? workingDirectory = null)
    {
        var startInfo = new ProcessStartInfo(fileName)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        if (!string.IsNullOrWhiteSpace(workingDirectory))
        {
            startInfo.WorkingDirectory = workingDirectory;
        }

        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        return startInfo;
    }
}

/// <summary>The text a process wrote to its standard output and standard error, collected line by line while it runs.</summary>
internal sealed class OutputBuffers
{
    private OutputBuffers(StringBuilder stdout, StringBuilder stderr)
    {
        Stdout = stdout;
        Stderr = stderr;
    }

    /// <summary>The lines written to standard output. Lock the builder before reading it while the process runs.</summary>
    public StringBuilder Stdout { get; }

    /// <summary>The lines written to standard error. Lock the builder before reading it while the process runs.</summary>
    public StringBuilder Stderr { get; }

    /// <summary>
    /// Subscribes to a process's output so its lines are collected. Call it before the process starts, then
    /// begin reading the redirected streams.
    /// </summary>
    /// <param name="process">The process whose output is collected.</param>
    /// <param name="onLine">Called with each line after it is appended; used to react to a line while the process runs.</param>
    /// <returns>The buffers that the lines are appended to.</returns>
    public static OutputBuffers Attach(Process process, Action<string>? onLine = null)
    {
        var buffers = new OutputBuffers(new StringBuilder(), new StringBuilder());
        process.OutputDataReceived += (_, e) => Append(buffers.Stdout, e.Data, onLine);
        process.ErrorDataReceived += (_, e) => Append(buffers.Stderr, e.Data, onLine);
        return buffers;
    }

    private static void Append(StringBuilder into, string? line, Action<string>? onLine)
    {
        if (line is null)
        {
            return;
        }

        lock (into)
        {
            into.AppendLine(line);
        }

        onLine?.Invoke(line);
    }
}
