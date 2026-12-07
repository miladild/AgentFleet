using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

/// <summary>
/// Removing the files a test run left in a worker's copy of the project goes through one remote command per batch, not one SFTP call
/// per file, and keeps every rule of the single delete: nothing outside the project, nothing frozen, nothing tracked, no backslash name.
/// </summary>
public sealed class WorkerLeftoverBatchTests
{
    private const string HubRoot = "C:/fleet-test/project";

    private sealed class RecordingLayer : IWorkerWorkspaceFileAccess
    {
        public List<string> Commands { get; } = [];

        public Func<string, string> Remote { get; set; } = _ => string.Empty;

        public bool Exists(string path) => false;

        public Task<string> ReadTextAsync(string path, CancellationToken cancellationToken) => Task.FromResult(string.Empty);

        public void CreateDirectoryTree(string path) { }

        public Task WriteTextAsync(string path, string content, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<string> RunRemoteAsync(string command, CancellationToken cancellationToken)
        {
            Commands.Add(command);
            return Task.FromResult(Remote(command));
        }
    }

    private static WorkerWorkspaceSession NewSession(RecordingLayer layer, params PlanFrozenTestFile[] frozen) => new(new WorkerSessionSetup("worker-leftovers",
        new FleetWorkerWorkspaceConfig("worker.example.test", "fleet-test", "C:/fleet-test/key", "SHA256:synthetic-host-key",
            "/tmp/fleet-test/workspaces", "linux"),
        HubRoot, TimeSpan.FromSeconds(1)), NullLogger.Instance, fileAccess: layer, scope: new WorkerPlanScope(frozen, null));

    private static string Full(string relative) => HubRoot + "/" + relative;

    [Fact]
    public async Task Many_files_are_removed_in_one_remote_command_and_the_removed_ones_are_reported()
    {
        var layer = new RecordingLayer();
        layer.Remote = command => command.Contains("rm -f", StringComparison.Ordinal)
            ? string.Concat(Enumerable.Range(0, 40).Select(index => $"data/{index}.json\0"))
            : string.Empty;
        using WorkerWorkspaceSession session = NewSession(layer);
        string[] files = [.. Enumerable.Range(0, 40).Select(index => Full($"data/{index}.json"))];

        IReadOnlyList<string> removed = await session.DeleteLeftoverBatchAsync(files, [], default);

        Assert.Equal(files, removed);
        string command = Assert.Single(layer.Commands);
        Assert.Contains("'data/0.json'", command, StringComparison.Ordinal);
        Assert.Contains("'data/39.json'", command, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Five_hundred_files_take_a_handful_of_commands_not_five_hundred()
    {
        var layer = new RecordingLayer();
        using WorkerWorkspaceSession session = NewSession(layer);
        string[] files = [.. Enumerable.Range(0, 500).Select(index => Full($"data/{index}.json"))];

        await session.DeleteLeftoverBatchAsync(files, [], default);

        Assert.Equal(500 / WorkerWorkspaceSession.LeftoverBatchSize, layer.Commands.Count);
    }

    [Fact]
    public async Task Folders_are_removed_after_the_files_in_a_command_of_their_own_that_only_removes_empty_ones()
    {
        var layer = new RecordingLayer();
        using WorkerWorkspaceSession session = NewSession(layer);

        await session.DeleteLeftoverBatchAsync([Full("data/a.json")], [Full("data")], default);

        Assert.Equal(2, layer.Commands.Count);
        Assert.Contains("rm -f", layer.Commands[0], StringComparison.Ordinal);
        Assert.Contains("rmdir", layer.Commands[1], StringComparison.Ordinal);
        Assert.DoesNotContain("rm -f", layer.Commands[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_path_outside_the_project_a_step_up_and_a_frozen_test_file_never_reach_the_worker()
    {
        var layer = new RecordingLayer();
        using WorkerWorkspaceSession session = NewSession(layer, new PlanFrozenTestFile("tests/keep.test.js", "0"));

        IReadOnlyList<string> removed = await session.DeleteLeftoverBatchAsync(
            ["C:/elsewhere/x.json", Full("../x.json"), Full("tests/keep.test.js")], [], default);

        Assert.Empty(removed);
        Assert.Empty(layer.Commands);
    }

    [Fact]
    public void A_name_with_spaces_quotes_and_shell_syntax_is_one_quoted_literal()
    {
        string command = WorkerWorkspaceSession.BuildLeftoverDeleteCommand("linux", "/work/plan",
            ["it's here.json", "a b/$(touch pwned).txt", "x;rm -rf y"], WorkerWorkspaceSession.LeftoverKind.File);

        Assert.Contains("'it'\\''s here.json'", command, StringComparison.Ordinal);
        Assert.Contains("'a b/$(touch pwned).txt'", command, StringComparison.Ordinal);
        Assert.Contains("'x;rm -rf y'", command, StringComparison.Ordinal);
    }

    [Fact]
    public void The_windows_script_quotes_each_name_as_a_powershell_literal()
    {
        string command = WorkerWorkspaceSession.BuildLeftoverDeleteCommand("windows", "/C:/work/plan", ["it's.json"], WorkerWorkspaceSession.LeftoverKind.File);

        Assert.Contains("'it''s.json'", command, StringComparison.Ordinal);
        Assert.Contains("REMOVED:", command, StringComparison.Ordinal);
    }

    [Fact]
    public void A_windows_name_holding_a_chaining_operator_still_runs_through_powershell_not_cmd()
    {
        string command = WorkerWorkspaceSession.BuildLeftoverDeleteCommand("windows", "/C:/work/plan", ["x&&calc&&y.txt"], WorkerWorkspaceSession.LeftoverKind.File);

        Assert.StartsWith("Set-Location -LiteralPath ", command, StringComparison.Ordinal);
        Assert.DoesNotContain("cmd.exe", command, StringComparison.Ordinal);
        Assert.Contains("'x&&calc&&y.txt'", command, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("a\u2019b", "'a\u2019\u2019b'")]
    [InlineData("a\u2018b", "'a\u2018\u2018b'")]
    [InlineData("a\u201Ab\u201B", "'a\u201A\u201Ab\u201B\u201B'")]
    [InlineData("it's", "'it''s'")]
    public void A_typographic_single_quote_in_a_name_is_doubled_so_powershell_keeps_it_literal(string name, string literal) =>
        Assert.Equal(literal, WorkerWorkspaceSession.PowerShellLiteral(name));

    // The command is run for real with a POSIX shell when one is present: a hostile name stays a name, a link is never followed.
    [Fact]
    public async Task The_command_removes_odd_names_and_refuses_links_and_paths_that_resolve_outside_the_folder()
    {
        string? bash = FindBash();
        if (bash is null)
        {
            return;
        }

        string temp = ScratchPaths.Unique("fleet-leftover-");
        string root = Path.Combine(temp, "root");
        string outside = Path.Combine(temp, "outside");
        Directory.CreateDirectory(Path.Combine(root, "a b"));
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(root, "it's.json"), "{}");
        File.WriteAllText(Path.Combine(root, "a b", "$(touch pwned).txt"), "{}");
        File.WriteAllText(Path.Combine(outside, "keep.txt"), "x");
        string posixRoot = ToPosix(root);
        bool linked = TryLink(Path.Combine(root, "link"), outside);

        string[] names = ["it's.json", "a b/$(touch pwned).txt", "link/keep.txt", "missing.txt"];
        string command = WorkerWorkspaceSession.BuildLeftoverDeleteCommand("linux", posixRoot, names, WorkerWorkspaceSession.LeftoverKind.File);
        string output = await RunBash(bash, command);

        Assert.Equal(["it's.json", "a b/$(touch pwned).txt"], output.Split('\0', StringSplitOptions.RemoveEmptyEntries));
        Assert.False(File.Exists(Path.Combine(root, "it's.json")));
        Assert.False(File.Exists(Path.Combine(root, "pwned")));
        Assert.True(File.Exists(Path.Combine(outside, "keep.txt")));
        if (linked)
        {
            Assert.True(Directory.Exists(Path.Combine(root, "link")));
        }

        Directory.Delete(temp, recursive: true);
    }

    [Fact]
    public async Task The_folder_command_removes_only_empty_folders()
    {
        string? bash = FindBash();
        if (bash is null)
        {
            return;
        }

        string temp = ScratchPaths.Unique("fleet-leftover-");
        string root = Path.Combine(temp, "root");
        Directory.CreateDirectory(Path.Combine(root, "empty"));
        Directory.CreateDirectory(Path.Combine(root, "full"));
        File.WriteAllText(Path.Combine(root, "full", "kept.txt"), "x");

        await RunBash(bash, WorkerWorkspaceSession.BuildLeftoverDeleteCommand("linux", ToPosix(root), ["empty", "full"], WorkerWorkspaceSession.LeftoverKind.EmptyFolder));

        Assert.False(Directory.Exists(Path.Combine(root, "empty")));
        Assert.True(File.Exists(Path.Combine(root, "full", "kept.txt")));
        Directory.Delete(temp, recursive: true);
    }

    private static string ToPosix(string path)
    {
        string full = Path.GetFullPath(path).Replace('\\', '/');
        return full.Length > 1 && full[1] == ':' ? "/" + char.ToLowerInvariant(full[0]) + full[2..] : full;
    }

    private static bool TryLink(string link, string target)
    {
        try
        {
            Directory.CreateSymbolicLink(link, target);
            return true;
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    private static string? FindBash()
    {
        string[] candidates = OperatingSystem.IsWindows()
            ? [@"C:\Program Files\Git\bin\bash.exe", @"C:\Program Files\Git\usr\bin\bash.exe"]
            : ["/bin/bash"];
        return candidates.FirstOrDefault(File.Exists);
    }

    private static async Task<string> RunBash(string bash, string command)
    {
        var start = new ProcessStartInfo(bash) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add(command);
        using Process process = Process.Start(start)!;
        Task<string> error = process.StandardError.ReadToEndAsync();
        string output = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        await error;
        return output;
    }
}
