using System.ComponentModel;
using System.Globalization;

namespace AgentFleet;

/// <summary>
/// Makes sure that a runner (train.py) inside WSL has really ended. Ending wsl.exe on Windows does not end what runs inside, and that may
/// still hold the graphics card, so the card is given back only after this has returned.
/// </summary>
/// <param name="wsl">Runs short commands inside the distro.</param>
/// <param name="files">Reads the runner's process id.</param>
/// <param name="pause">The time between two looks.</param>
internal sealed class ModelLabRunnerEnd(ILabWsl wsl, ILabWslFiles files, TimeSpan pause)
{
    /// <summary>The file in a run's folder that holds the runner's process id.</summary>
    public const string PidFile = "runner.pid";

    // A runner that was cut off right after its start may not have written its process id yet.
    private const int LooksForPid = 5;

    // How often a runner that was told to end is looked at before it is ended for good: half a minute with the usual pause.
    private const int LooksBeforeKill = 15;

    // How often in a row WSL may fail to say. Each failure can take minutes when WSL hangs; one that fails at once runs nothing.
    private const int MostUnanswered = 30;

    private enum RunnerState
    {
        Runs,
        Gone,
        Unknown,
    }

    /// <summary>
    /// Waits until the runner of a run has ended, for as long as it takes to clear up after itself. One that takes too long is ended for
    /// good, and is waited for after that as well. Only a process that runs train.py is touched. Never throws.
    /// </summary>
    /// <param name="distro">The WSL distro the runner is in.</param>
    /// <param name="runDir">The run's folder, which holds the runner's process id.</param>
    /// <param name="terminate">True to tell the runner to end first; false when it has been told already.</param>
    public async Task EndAsync(string distro, string runDir, bool terminate)
    {
        string? pid = await PidAsync(distro, runDir);
        if (pid is null)
        {
            return;
        }

        bool told = !terminate;
        int looksSinceTold = 0;
        int unanswered = 0;
        while (true)
        {
            RunnerState state = await LookAsync(distro, pid);
            unanswered = state == RunnerState.Unknown ? unanswered + 1 : 0;
            if (state == RunnerState.Gone || unanswered >= MostUnanswered)
            {
                return;
            }

            if (state == RunnerState.Runs && (!told || looksSinceTold >= LooksBeforeKill))
            {
                await SignalAsync(distro, pid, told ? "-KILL" : "-TERM", CancellationToken.None);
                told = true;
                looksSinceTold = 0;
            }

            looksSinceTold++;
            await Task.Delay(pause);
        }
    }

    /// <summary>Tells the runner of a run to end, when it has written its process id, and does not wait for it.</summary>
    public async Task TellAsync(string distro, string runDir, CancellationToken ct)
    {
        if (ReadPid(files, distro, ModelLabTrainingPaths.Join(runDir, PidFile)) is { } pid)
        {
            await SignalAsync(distro, pid, "-TERM", ct);
        }
    }

    /// <summary>The process id in a file, or null when there is no such file, it cannot be read or it holds no process id above 1.</summary>
    public static string? ReadPid(ILabWslFiles files, string distro, string path)
    {
        try
        {
            return files.FileExists(distro, path) ? ParsePid(files.ReadAllText(distro, path)) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The process id in a text, or null when it is not one above 1.</summary>
    public static string? ParsePid(string text)
    {
        string value = text.Trim();
        return value.Length > 0 && value.All(char.IsAsciiDigit) &&
            int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int pid) && pid > 1
            ? value
            : null;
    }

    private async Task<string?> PidAsync(string distro, string runDir)
    {
        string path = ModelLabTrainingPaths.Join(runDir, PidFile);
        for (int look = 1; ; look++)
        {
            if (ReadPid(files, distro, path) is { } pid)
            {
                return pid;
            }

            if (look == LooksForPid)
            {
                return null;
            }

            await Task.Delay(pause);
        }
    }

    // cat answers 0 with the command line, or 1 when there is no such process. Any other end is WSL's own, and says nothing of the runner.
    private async Task<RunnerState> LookAsync(string distro, string pid)
    {
        try
        {
            LabWslResult command = await wsl.RunAsync(distro, ["cat", $"/proc/{pid}/cmdline"], CancellationToken.None);
            return command.ExitCode switch
            {
                0 => command.Output.Contains(ModelLabTrainerFiles.TrainerFile, StringComparison.Ordinal) ? RunnerState.Runs : RunnerState.Gone,
                1 => RunnerState.Gone,
                _ => RunnerState.Unknown,
            };
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or IOException)
        {
            return RunnerState.Unknown;
        }
    }

    private async Task SignalAsync(string distro, string pid, string signal, CancellationToken ct)
    {
        try
        {
            await wsl.RunAsync(distro, ["kill", signal, pid], ct);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Whether it worked shows at the next look.
        }
    }
}
