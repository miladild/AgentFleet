namespace AgentFleet.Tests;

/// <summary>
/// The runner behind the start button, against a harmless shell command (never Junie Local's own program): a program that cannot
/// be started gives nothing, the exit code comes back, a program that runs too long is ended and reported as timed out, the
/// program runs in the folder it is given, and the keys the fleet uses for its engines are not in its environment.
/// </summary>
[Collection(JunieEnvironment.Collection)]
public sealed class JunieLauncherProgramTests : IDisposable
{
    private readonly ScratchFolder _folder = new("fleet-junie-run-", ScratchTeardown.Tolerant);
    private readonly JunieEnvironment _environment = new();

    public void Dispose()
    {
        _environment.Dispose();
        _folder.Dispose();
    }

    // The shell and the arguments that run one line of script.
    private static (string Program, string[] Arguments) Shell(string windows, string unix) =>
        OperatingSystem.IsWindows() ? ("cmd.exe", ["/d", "/c", windows]) : ("/bin/sh", ["-c", unix]);

    private Task<QuickProcess.Result?> RunAsync((string Program, string[] Arguments) command, TimeSpan timeout) =>
        JunieLauncher.RunProgramAsync(command.Program, command.Arguments, _folder.Path, timeout, CancellationToken.None);

    [Fact]
    public async Task A_program_that_cannot_be_started_gives_nothing()
    {
        QuickProcess.Result? result = await JunieLauncher.RunProgramAsync(
            _folder.Combine("no-such-program"), ["control", "start"], _folder.Path, TimeSpan.FromSeconds(10), CancellationToken.None);

        Assert.Null(result);
    }

    [Fact]
    public async Task The_exit_code_comes_back_and_nothing_is_read_from_the_program()
    {
        QuickProcess.Result? result = await RunAsync(Shell("exit 3", "exit 3"), TimeSpan.FromSeconds(30));

        Assert.NotNull(result);
        Assert.Equal(3, result.ExitCode);
        Assert.False(result.TimedOut);
        Assert.Empty(result.Output);
        Assert.Empty(result.Error);
    }

    [Fact]
    public async Task A_program_that_runs_too_long_is_ended_and_reported_as_timed_out()
    {
        DateTime began = DateTime.UtcNow;

        QuickProcess.Result? result = await RunAsync(Shell("ping -n 60 127.0.0.1 > nul", "sleep 60"), TimeSpan.FromSeconds(1));

        Assert.NotNull(result);
        Assert.True(result.TimedOut);
        Assert.True(DateTime.UtcNow - began < TimeSpan.FromSeconds(30), "The program was not ended when its time ran out.");
    }

    [Fact]
    public async Task The_program_runs_in_the_folder_it_is_given()
    {
        QuickProcess.Result? result = await RunAsync(Shell("cd > where.txt", "pwd > where.txt"), TimeSpan.FromSeconds(30));

        Assert.Equal(0, result?.ExitCode);
        string where = (await File.ReadAllTextAsync(_folder.Combine("where.txt"))).Trim();
        Assert.Equal(Path.TrimEndingDirectorySeparator(_folder.Path), Path.TrimEndingDirectorySeparator(where), PathComparison.Comparer);
    }

    [Fact]
    public async Task The_keys_the_fleet_uses_for_its_engines_are_not_given_to_the_program()
    {
        _environment.UseKey("test-key-1");
        _environment.UseMagnitudeKey("test-key-2");

        QuickProcess.Result? junie = await RunAsync(
            Shell($"if defined {NodeApi.JunieKeyVariable} (exit 7) else (exit 0)", $"if [ -n \"${NodeApi.JunieKeyVariable}\" ]; then exit 7; fi"), TimeSpan.FromSeconds(30));
        QuickProcess.Result? magnitude = await RunAsync(
            Shell($"if defined {NodeApi.MagnitudeKeyVariable} (exit 7) else (exit 0)", $"if [ -n \"${NodeApi.MagnitudeKeyVariable}\" ]; then exit 7; fi"), TimeSpan.FromSeconds(30));

        Assert.Equal(0, junie?.ExitCode);
        Assert.Equal(0, magnitude?.ExitCode);
    }
}
