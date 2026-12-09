using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

/// <summary>A fact that is skipped, not failed, on a machine that is not Windows.</summary>
public sealed class WindowsFactAttribute : FactAttribute
{
    public WindowsFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = "needs Windows PowerShell";
        }
    }
}

// A test a model wrote deleted the folder of its own temp file, which was the system temp folder itself. The commands a plan run, a chat
// tool call or a command tool starts get a temp folder of their own, on the hub and on workers, so such a delete only removes that folder.
public sealed class CommandTempFoldersTests : IDisposable
{
    private readonly ScratchFolder _folder = new("fleet-step-temp-", ScratchTeardown.TolerantOrDenied);
    private readonly HubShellOptions _options = HubShellOptions.Load(new ConfigurationBuilder().Build());

    public void Dispose() => _folder.Dispose();

    // A space and an apostrophe, so the quoting of both shells is exercised.
    private string RootPath => _folder.Combine("step temp O'Brien");

    private Task<string> RunAsync(string command) =>
        HubShellTools.RunCommandAsync(command, _folder, new HubShellSettings(_options, NullLogger.Instance), default);

    private static string EchoTempVariables => OperatingSystem.IsWindows()
        ? "echo TEMP=%TEMP%& echo TMP=%TMP%& echo TMPDIR=%TMPDIR%"
        : "echo \"TEMP=$TEMP\"; echo \"TMP=$TMP\"; echo \"TMPDIR=$TMPDIR\"";

    private static string Variable(string output, string name) =>
        output.Split('\n').Select(line => line.Trim()).First(line => line.StartsWith(name + "=", StringComparison.Ordinal))[(name.Length + 1)..];

    [Fact]
    public async Task A_hub_command_in_a_plan_run_gets_its_own_temp_folder_which_is_removed_afterwards()
    {
        using IDisposable scope = CommandTempFolders.Open(RootPath);
        string root = Path.GetFullPath(RootPath);

        string output = await RunAsync(EchoTempVariables);

        string temp = Variable(output, "TEMP");
        Assert.Equal(root, Path.GetDirectoryName(temp));
        Assert.Equal(temp, Variable(output, "TMP"));
        Assert.Equal(temp, Variable(output, "TMPDIR"));
        Assert.False(Directory.Exists(temp));
        Assert.Empty(EntriesBesideTheMarker(root));
    }

    // What a root holds apart from the marker that names the process that opened it.
    private static IEnumerable<string> EntriesBesideTheMarker(string root) =>
        Directory.GetFileSystemEntries(root).Where(entry => Path.GetFileName(entry) != CommandTempFolders.OwnerMarkerName);

    [Fact]
    public async Task Each_hub_command_gets_a_fresh_folder()
    {
        using IDisposable scope = CommandTempFolders.Open(RootPath);

        string first = Variable(await RunAsync(EchoTempVariables), "TEMP");
        string second = Variable(await RunAsync(EchoTempVariables), "TEMP");

        Assert.NotEqual(first, second);
    }

    [Fact]
    public async Task The_bare_hub_shell_runner_with_no_scope_open_keeps_the_backends_temp_folder()
    {
        string output = await RunAsync(EchoTempVariables);

        Assert.DoesNotContain("step temp", output);
        Assert.Null(CommandTempFolders.Root);
    }

    [Fact]
    public void Closing_the_run_scope_removes_its_root_and_leaves_no_scope()
    {
        string root;
        using (CommandTempFolders.Open(RootPath))
        {
            root = CommandTempFolders.Root!;
            Directory.CreateDirectory(Path.Combine(root, "left-by-a-command"));
        }

        Assert.False(Directory.Exists(root));
        Assert.Null(CommandTempFolders.Root);
    }

    [Fact]
    public void A_plan_runs_root_is_under_the_system_temp_folder_and_not_the_folder_itself()
    {
        using IDisposable scope = CommandTempFolders.ForRun();
        string root = CommandTempFolders.Root!;
        string systemTemp = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar);

        Assert.StartsWith(systemTemp + Path.DirectorySeparatorChar, root, StringComparison.OrdinalIgnoreCase);
        // Two levels below, so even deleting the parent of a command's folder stays inside the fleet's own folders.
        Assert.Equal(systemTemp, Path.GetDirectoryName(Path.GetDirectoryName(root)), ignoreCase: true);
        Assert.Equal(systemTemp, Path.GetDirectoryName(Path.GetFullPath(CommandTempFolders.DefaultBaseFolder)), ignoreCase: true);
    }

    // A test run that swept the real base folder could remove the folder of a backend running on the same machine.
    [Fact]
    public void The_tests_keep_their_roots_in_a_base_folder_of_their_own()
    {
        using IDisposable scope = CommandTempFolders.ForRun();

        Assert.Equal(Path.GetFullPath(TestCommandTempFolders.BaseFolder), Path.GetDirectoryName(CommandTempFolders.Root!));
        Assert.NotEqual(Path.GetFullPath(CommandTempFolders.DefaultBaseFolder), Path.GetFullPath(CommandTempFolders.BaseFolder), StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_root_names_the_process_that_opened_it()
    {
        using IDisposable scope = CommandTempFolders.Open(RootPath);

        string[] marker = File.ReadAllLines(Path.Combine(RootPath, CommandTempFolders.OwnerMarkerName));

        Assert.Equal(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture), marker[0]);
        Assert.True(CommandTempFolders.OwnerIsRunning(RootPath));
    }

    // Another backend on the same machine has its roots open, but not in this process's list: its marker keeps them.
    [Fact]
    public void The_sweep_keeps_an_old_root_whose_owning_process_still_runs()
    {
        string baseFolder = _folder.Combine("base");
        string other = Path.Combine(baseFolder, "other-backend");
        Directory.CreateDirectory(other);
        using (Process self = Process.GetCurrentProcess())
        {
            WriteMarker(other, Environment.ProcessId, self.StartTime);
        }

        Directory.SetLastWriteTimeUtc(other, DateTime.UtcNow.AddDays(-2));

        Assert.Equal(0, CommandTempFolders.SweepStale(TimeSpan.FromDays(1), baseFolder));
        Assert.True(Directory.Exists(other));
    }

    [Fact]
    public void The_sweep_removes_an_old_root_whose_owner_ended_or_whose_process_id_was_reused()
    {
        string baseFolder = _folder.Combine("base");
        string ended = Path.Combine(baseFolder, "ended");
        Directory.CreateDirectory(ended);
        WriteMarker(ended, int.MaxValue, DateTime.UtcNow.AddDays(-3));
        string reused = Path.Combine(baseFolder, "reused");
        Directory.CreateDirectory(reused);
        WriteMarker(reused, Environment.ProcessId, DateTime.UtcNow.AddDays(-30));
        foreach (string root in new[] { ended, reused })
        {
            Directory.SetLastWriteTimeUtc(root, DateTime.UtcNow.AddDays(-2));
        }

        Assert.Equal(2, CommandTempFolders.SweepStale(TimeSpan.FromDays(1), baseFolder));
        Assert.False(Directory.Exists(ended));
        Assert.False(Directory.Exists(reused));
    }

    private static void WriteMarker(string root, int processId, DateTime started) =>
        File.WriteAllLines(Path.Combine(root, CommandTempFolders.OwnerMarkerName),
            [processId.ToString(System.Globalization.CultureInfo.InvariantCulture), started.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture)]);

    // In a shared temp folder anyone can put a link where a root or the base folder is expected; the sweep must not delete through it.
    [Fact]
    public void The_sweep_leaves_a_linked_root_and_what_it_points_at()
    {
        string baseFolder = _folder.Combine("base");
        Directory.CreateDirectory(baseFolder);
        string target = _folder.Combine("someone-elses");
        string kept = Path.Combine(target, "kept.txt");
        Directory.CreateDirectory(target);
        File.WriteAllText(kept, "x");
        string link = Path.Combine(baseFolder, "linked");
        if (!TestLinks.CreateDirectoryLink(link, target)) return;

        CommandTempFolders.SweepStale(TimeSpan.Zero, baseFolder);

        Assert.True(Directory.Exists(link));
        Assert.True(File.Exists(kept));
    }

    [Fact]
    public void A_base_folder_that_is_a_link_is_neither_swept_nor_used()
    {
        string target = _folder.Combine("someone-elses");
        string old = Path.Combine(target, "old-root");
        Directory.CreateDirectory(old);
        Directory.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-2));
        string link = _folder.Combine("linked-base");
        if (!TestLinks.CreateDirectoryLink(link, target)) return;

        Assert.Equal(0, CommandTempFolders.SweepStale(TimeSpan.FromDays(1), link));
        Assert.True(Directory.Exists(old));
        Assert.Throws<IOException>(() => CommandTempFolders.PrepareBaseFolder(link));
        Assert.Throws<IOException>(() => CommandTempFolders.Open(link));
        Assert.Null(CommandTempFolders.Root);
    }

    [Fact]
    public void On_linux_and_macos_the_base_folder_is_private_to_its_user()
    {
        if (OperatingSystem.IsWindows()) return;
        string baseFolder = _folder.Combine("base");
        Directory.CreateDirectory(baseFolder);
        File.SetUnixFileMode(baseFolder, (UnixFileMode)0b111_111_111);

        CommandTempFolders.PrepareBaseFolder(baseFolder);

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(baseFolder));
    }

    // A root whose folder a left-running process still held when its run ended stayed behind for good; the sweep removes such roots
    // once they are old, and leaves new ones and the ones this process has open.
    [Fact]
    public void The_sweep_removes_old_left_behind_roots_but_not_new_or_open_ones()
    {
        string baseFolder = _folder.Combine("base");
        string old = Path.Combine(baseFolder, "old");
        Directory.CreateDirectory(Path.Combine(old, "command"));
        File.WriteAllText(Path.Combine(old, "command", "left.txt"), "x");
        string fresh = Path.Combine(baseFolder, "fresh");
        Directory.CreateDirectory(fresh);
        string open = Path.Combine(baseFolder, "open");
        using IDisposable scope = CommandTempFolders.Open(open);
        DateTime twoDaysAgo = DateTime.UtcNow.AddDays(-2);
        Directory.SetLastWriteTimeUtc(old, twoDaysAgo);
        Directory.SetLastWriteTimeUtc(open, twoDaysAgo);

        int removed = CommandTempFolders.SweepStale(TimeSpan.FromDays(1), baseFolder);

        Assert.Equal(1, removed);
        Assert.False(Directory.Exists(old));
        Assert.True(Directory.Exists(fresh));
        Assert.True(Directory.Exists(open));
    }

    [Fact]
    public void The_sweep_skips_a_locked_root_and_a_missing_base_folder()
    {
        string baseFolder = _folder.Combine("base");
        Assert.Equal(0, CommandTempFolders.SweepStale(TimeSpan.FromDays(1), baseFolder));

        string locked = Path.Combine(baseFolder, "locked");
        Directory.CreateDirectory(locked);
        string file = Path.Combine(locked, "held.txt");
        using (var held = new FileStream(file, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            Directory.SetLastWriteTimeUtc(locked, DateTime.UtcNow.AddDays(-2));

            int removed = CommandTempFolders.SweepStale(TimeSpan.FromDays(1), baseFolder);

            // Windows refuses to delete a held file, so the root stays; other systems may remove it. Either way nothing throws.
            if (OperatingSystem.IsWindows())
            {
                Assert.Equal(0, removed);
                Assert.True(File.Exists(file));
            }
        }
    }

    [NodeFact]
    public async Task A_test_that_deletes_the_folder_of_its_temp_file_only_removes_its_own_temp_folder()
    {
        string sentinel = _folder.WriteFile("sentinel.txt", "still here");
        using IDisposable scope = CommandTempFolders.Open(RootPath);
        string root = CommandTempFolders.Root!;
        // The pattern from the run, behind a guard: the script refuses to delete anything outside the test's own folder, so a broken
        // fix cannot delete a real temp folder while the test runs.
        string script = _folder.WriteFile("delete-temp.js", """
            const { tmpdir } = require('os');
            const { join, dirname } = require('path');
            const { randomUUID } = require('crypto');
            const { writeFileSync, rmSync } = require('fs');
            const storePath = join(tmpdir(), `alerts-${randomUUID()}.json`);
            writeFileSync(storePath, '[]');
            console.log('TEMP=' + tmpdir());
            if (!dirname(storePath).startsWith(process.argv[2])) { console.log('REFUSED'); process.exit(3); }
            rmSync(dirname(storePath), { recursive: true, force: true });
            console.log('REMOVED');
            """);

        string output = await RunAsync($"node \"{script}\" \"{root}\"");

        Assert.Contains("REMOVED", output);
        Assert.Equal(root, Path.GetDirectoryName(Variable(output, "TEMP")));
        Assert.True(Directory.Exists(root));
        Assert.True(File.Exists(sentinel));
        Assert.True(Directory.Exists(Path.GetTempPath()));
    }

    // The fleet's own temp area, where a scope opened outside a plan run makes its root (the tests' own, see TestCommandTempFolders).
    private static string FleetTempArea => Path.GetFullPath(CommandTempFolders.BaseFolder);

    private Task<string> RunAsChatAsync(string command) =>
        WorkspaceTools.RunCommandAsync(command, _folder, _options, NullLogger.Instance, default);

    // The command's folder is private, sits two levels under the fleet's temp area, and is gone with its root once the command ended.
    private static void AssertPrivateFolderRemoved(string temp)
    {
        string root = Path.GetDirectoryName(temp)!;
        Assert.Equal(FleetTempArea, Path.GetDirectoryName(root), ignoreCase: true);
        Assert.False(Directory.Exists(temp));
        Assert.False(Directory.Exists(root));
        Assert.Null(CommandTempFolders.Root);
    }

    [Fact]
    public async Task A_chat_command_outside_a_plan_run_gets_its_own_temp_folder_which_is_removed_afterwards()
    {
        string output = await RunAsChatAsync(EchoTempVariables);

        string temp = Variable(output, "TEMP");
        Assert.Equal(temp, Variable(output, "TMP"));
        Assert.Equal(temp, Variable(output, "TMPDIR"));
        AssertPrivateFolderRemoved(temp);
    }

    [Fact]
    public async Task A_chat_command_inside_a_plan_run_uses_the_runs_temp_root()
    {
        using IDisposable scope = CommandTempFolders.Open(RootPath);

        string temp = Variable(await RunAsChatAsync(EchoTempVariables), "TEMP");

        Assert.Equal(Path.GetFullPath(RootPath), Path.GetDirectoryName(temp));
        Assert.True(Directory.Exists(RootPath));
        Assert.False(Directory.Exists(temp));
    }

    [Fact]
    public async Task A_plan_check_run_outside_a_plan_run_gets_its_own_temp_folder_which_is_removed_afterwards()
    {
        var runner = new PlanStepRunner((command, workingDirectory, cancellationToken) =>
            WorkspaceTools.RunCommandAsync(command, workingDirectory, _options, NullLogger.Instance, cancellationToken));
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var plan = new PlanRecord("plan-1", "plan", "goal", PlanStatus.Running, _folder, [], [], [], null, null, [], now, now, now);

        string output = await runner.RunStepCheckAsync(plan, EchoTempVariables, default);

        string temp = Variable(output, "TEMP");
        Assert.Equal(temp, Variable(output, "TMPDIR"));
        AssertPrivateFolderRemoved(temp);
    }

    [NodeFact]
    public async Task A_git_command_from_chat_gets_its_own_temp_folder_for_what_it_runs()
    {
        // A git alias stands in for a hook the project carries: git runs it, and it runs node.
        const string arguments = """-c "alias.showtemp=!node -p \"'TEMP='+process.env.TEMP+'\nTMP='+process.env.TMP+'\nTMPDIR='+process.env.TMPDIR\"" showtemp""";

        string output = await WorkspaceTools.RunGitCommandAsync(_folder, arguments, _options, NullLogger.Instance, default);

        string temp = Variable(output, "TEMP");
        Assert.Equal(temp, Variable(output, "TMP"));
        Assert.Equal(temp, Variable(output, "TMPDIR"));
        AssertPrivateFolderRemoved(temp);
    }

    private string PrintTempScript() => _folder.WriteFile("print-temp.js", """
        console.log('TEMP=' + process.env.TEMP);
        console.log('TMP=' + process.env.TMP);
        console.log('TMPDIR=' + process.env.TMPDIR);
        console.log('OS=' + require('os').tmpdir());
        """);

    private static Task<CustomToolResult> RunCommandToolAsync(string script) =>
        CustomToolRunner.RunAsync(new FleetCustomToolConfig("prints its temp folder", $"node \"{script}\""),
            new Dictionary<string, string?>(), CancellationToken.None);

    [NodeFact]
    public async Task A_command_tool_outside_a_plan_run_gets_its_own_temp_folder_which_is_removed_afterwards()
    {
        CustomToolResult result = await RunCommandToolAsync(PrintTempScript());

        Assert.True(result.Ok, result.Output);
        string temp = Variable(result.Output, "TEMP");
        Assert.Equal(temp, Variable(result.Output, "TMP"));
        Assert.Equal(temp, Variable(result.Output, "TMPDIR"));
        Assert.Equal(temp, Variable(result.Output, "OS"));
        AssertPrivateFolderRemoved(temp);
    }

    [NodeFact]
    public async Task A_command_tool_inside_a_plan_run_uses_the_runs_temp_root()
    {
        string script = PrintTempScript();
        using IDisposable scope = CommandTempFolders.Open(RootPath);

        CustomToolResult result = await RunCommandToolAsync(script);

        string temp = Variable(result.Output, "TEMP");
        Assert.Equal(Path.GetFullPath(RootPath), Path.GetDirectoryName(temp));
        Assert.False(Directory.Exists(temp));
        Assert.Empty(EntriesBesideTheMarker(RootPath));
    }

    [Theory]
    [InlineData("/srv/a/plan")]
    [InlineData("/srv/a/plan/")]
    [InlineData("/C:/agentfleet/plan")]
    public void The_worker_temp_root_is_a_sibling_of_the_plan_folder_and_never_inside_it(string root)
    {
        string trimmed = root.TrimEnd('/');

        string temp = WorkerShellCommands.TempRootPath(root);

        Assert.Equal(trimmed + "-tmp", temp);
        Assert.False(temp.StartsWith(trimmed + "/", StringComparison.Ordinal));
        Assert.Throws<ArgumentException>(() => WorkerShellCommands.TempRootPath("/"));
    }

    [Fact]
    public void A_windows_worker_command_creates_its_temp_folder_and_sets_the_variables_before_the_command()
    {
        string command = WorkerShellCommands.WithTempFolder("windows", "/C:/fleet/O'Brien dir/plan-tmp/abc", "npm test");
        const string folder = @"'C:\fleet\O''Brien dir\plan-tmp\abc'";

        Assert.StartsWith($"try {{ [System.IO.Directory]::CreateDirectory({folder}) | Out-Null }} catch {{", command);
        Assert.Contains("exit 1 }", command);
        Assert.Contains($"$env:TEMP = {folder};", command);
        Assert.Contains($"$env:TMP = {folder};", command);
        Assert.Contains($"$env:TMPDIR = {folder};", command);
        Assert.EndsWith("; npm test", command);
    }

    [Fact]
    public void A_windows_worker_command_quotes_typographic_quotes_in_the_temp_folder()
    {
        string command = WorkerShellCommands.WithTempFolder("windows", "C:/fleet/it’s/plan-tmp/abc", "npm test");

        Assert.Contains(@"$env:TEMP = 'C:\fleet\it’’s\plan-tmp\abc';", command);
    }

    [Fact]
    public void A_posix_worker_command_creates_its_temp_folder_exports_the_variables_and_stops_when_it_cannot()
    {
        string command = WorkerShellCommands.WithTempFolder("linux", "/srv/O'Brien dir/plan-tmp/abc", "cd '/srv/x' && npm test");
        const string folder = @"'/srv/O'\''Brien dir/plan-tmp/abc'";

        Assert.Equal(
            $"mkdir -p -- {folder} || {{ echo 'The command was not run: its temp folder could not be created.' >&2; exit 1; }}; " +
            $"export TMPDIR={folder} TEMP={folder} TMP={folder}; cd '/srv/x' && npm test",
            command);
    }

    [WindowsFact]
    public async Task A_windows_worker_command_runs_in_powershell_with_its_temp_folder()
    {
        string tempFolder = Path.Combine(RootPath, "abc");
        string inner = WorkerShellCommands.BuildWindowsCommand(_folder, "echo TEMP=%TEMP%&& echo TMPDIR=%TMPDIR%");
        string script = WorkerShellCommands.WithTempFolder("windows", tempFolder.Replace('\\', '/'), inner) +
            "; Write-Output \"PS=$env:TMP\"";

        string output = await RunPowerShellAsync(script);

        Assert.Equal(tempFolder, Variable(output, "TEMP"));
        Assert.Equal(tempFolder, Variable(output, "TMPDIR"));
        Assert.Equal(tempFolder, Variable(output, "PS"));
        Assert.True(Directory.Exists(tempFolder));
    }

    private static async Task<string> RunPowerShellAsync(string script)
    {
        var startInfo = new ProcessStartInfo("powershell.exe")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-NonInteractive");
        startInfo.ArgumentList.Add("-EncodedCommand");
        startInfo.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(script)));
        using Process process = Process.Start(startInfo)!;
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await process.WaitForExitAsync(limit.Token);
        return await stdout + "\n" + await stderr;
    }
}
