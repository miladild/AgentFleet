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

    /// <summary>What a job says while WSL does not tell whether its runner has ended: why the card is held, and what to do.</summary>
    public const string NoAnswer =
        "WSL does not say whether the training process has ended, so the graphics card stays reserved for it. Run \"wsl --shutdown\" in a terminal: " +
        "that ends everything in WSL, and the lab looks again by itself. If this message stays, restart the computer.";

    // A runner that was cut off right after its start may not have written its process id yet.
    private const int LooksForPid = 5;

    // How often a runner that was told to end is looked at before it is ended for good: half a minute with the usual pause.
    private const int LooksBeforeKill = 15;

    // How often in a row WSL may fail to say before the job says so. Each failure can take minutes when WSL hangs.
    private const int LooksBeforeNoAnswer = 3;

    // From then on the pause between two looks is this many times as long.
    private const int SlowerWithoutAnswer = 15;

    private enum RunnerState
    {
        Runs,
        Gone,
        NoPidFile,
        Unknown,
    }

    /// <summary>
    /// Waits until the runner of a run has ended, for as long as it takes to clear up after itself. One that takes too long is ended for
    /// good, and is waited for after that as well. Only a process that runs train.py is touched. While WSL does not answer, or the process
    /// id cannot be read, the runner counts as running: this returns only once WSL has said that it is gone. Never throws.
    /// </summary>
    /// <param name="distro">The WSL distro the runner is in.</param>
    /// <param name="runDir">The run's folder, which holds the runner's process id.</param>
    /// <param name="terminate">True to tell the runner to end first; false when it has been told already.</param>
    /// <param name="onNoAnswer">Called when WSL has not said for several looks whether the runner has ended (see <see cref="NoAnswer"/>).</param>
    public async Task EndAsync(string distro, string runDir, bool terminate, Action? onNoAnswer = null)
    {
        string pidPath = ModelLabTrainingPaths.Join(runDir, PidFile);
        string? pid = null;
        bool told = !terminate;
        int looksSinceTold = 0;
        int withoutPidFile = 0;
        int unanswered = 0;
        while (true)
        {
            pid ??= ReadPid(files, distro, pidPath);
            RunnerState state = await LookAsync(distro, pid, pidPath);
            withoutPidFile = state == RunnerState.NoPidFile ? withoutPidFile + 1 : 0;
            unanswered = state == RunnerState.Unknown ? unanswered + 1 : 0;
            if (state == RunnerState.Gone || withoutPidFile == LooksForPid)
            {
                return;
            }

            if (unanswered == LooksBeforeNoAnswer)
            {
                onNoAnswer?.Invoke();
            }

            if (state == RunnerState.Runs && (!told || looksSinceTold >= LooksBeforeKill))
            {
                await SignalAsync(distro, pid!, told ? "-KILL" : "-TERM", CancellationToken.None);
                told = true;
                looksSinceTold = 0;
            }

            looksSinceTold++;
            await Task.Delay(unanswered < LooksBeforeNoAnswer ? pause : pause * SlowerWithoutAnswer);
        }
    }

    /// <summary>True when the computer was started after a time: a runner from before that is gone, whatever WSL says or does not say.</summary>
    /// <param name="time">When the runner's job was started.</param>
    /// <param name="now">The time now, by the same clock.</param>
    public static bool ComputerStartedAfter(DateTimeOffset time, DateTimeOffset now) =>
        now - TimeSpan.FromMilliseconds(Environment.TickCount64) > time;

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

    // Asks for the command line of the process, or, without a process id, whether there is a file that should hold it: the network share
    // says "no such file" as well when WSL does not answer. Both commands end with 1 for no; an end above that is WSL's own, and says
    // nothing of the runner.
    private async Task<RunnerState> LookAsync(string distro, string? pid, string pidPath)
    {
        string[] question = pid is null ? ["test", "-e", pidPath] : ["cat", $"/proc/{pid}/cmdline"];
        try
        {
            LabWslResult command = await wsl.RunAsync(distro, question, CancellationToken.None);
            return command.ExitCode switch
            {
                0 when pid is null => RunnerState.Unknown,
                1 when pid is null => RunnerState.NoPidFile,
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
