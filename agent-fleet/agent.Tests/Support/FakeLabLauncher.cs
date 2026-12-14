using System.Diagnostics;

namespace AgentFleet.Tests;

/// <summary>Starts fake processes for the model lab: nothing runs, and each test decides how a process ends.</summary>
internal sealed class FakeLabLauncher : ILabProcessLauncher
{
    /// <summary>The start info of every process the lab asked for, in order.</summary>
    public List<ProcessStartInfo> Started { get; } = [];

    /// <summary>The fake processes, in the order they were started.</summary>
    public List<FakeLabProcess> Processes { get; } = [];

    /// <summary>The exit code of the benchmark backend's stop script, which ends as soon as it starts. Zero unless a test says otherwise.</summary>
    public int StopExitCode { get; init; }

    /// <summary>Runs when a process starts, to write results or finish it.</summary>
    public Action<ProcessStartInfo, FakeLabProcess>? OnStart { get; init; }

    /// <inheritdoc />
    public ILabProcess Start(ProcessStartInfo startInfo)
    {
        var process = new FakeLabProcess();
        Started.Add(startInfo);
        Processes.Add(process);
        // The benchmark backend's stop script ends at once; the tests decide only how the benchmark scripts end.
        if (startInfo.ArgumentList.Contains("-Stop")) process.Finish(StopExitCode);
        OnStart?.Invoke(startInfo, process);
        return process;
    }
}

/// <summary>A process that ends only when the test finishes it, or when it is killed.</summary>
internal sealed class FakeLabProcess : ILabProcess
{
    private readonly TaskCompletionSource<int> _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>The lines the fake process printed, returned as its output tail.</summary>
    public List<string> Output { get; } = [];

    /// <summary>True once the lab asked for the process tree to be ended.</summary>
    public bool Killed { get; private set; }

    /// <inheritdoc />
    public Task<int> Exited => _exited.Task;

    /// <inheritdoc />
    public bool HasExited => _exited.Task.IsCompleted;

    /// <inheritdoc />
    public IReadOnlyList<string> RecentOutput() => Output;

    /// <inheritdoc />
    public void KillTree()
    {
        if (HasExited) return;
        Killed = true;
        _exited.TrySetResult(-1);
    }

    /// <summary>Ends the process with an exit code, as if the script had returned.</summary>
    public void Finish(int code) => _exited.TrySetResult(code);
}
