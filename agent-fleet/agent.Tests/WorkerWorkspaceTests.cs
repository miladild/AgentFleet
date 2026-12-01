using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging.Abstractions;
using Renci.SshNet;

namespace AgentFleet.Tests;

public sealed class WorkerWorkspaceTests : PlanTestBase
{
    private sealed class FakeFileAccess : IWorkerWorkspaceFileAccess
    {
        public Dictionary<string, string> Files { get; } = new(StringComparer.Ordinal);
        public int Writes { get; private set; }
        public bool Exists(string path) => Files.ContainsKey(path);
        public Task<string> ReadTextAsync(string path, CancellationToken cancellationToken) => Task.FromResult(Files[path]);
        public void CreateDirectoryTree(string path) { }
        public Task WriteTextAsync(string path, string content, CancellationToken cancellationToken)
        {
            Writes++;
            Files[path] = content;
            return Task.CompletedTask;
        }
    }

    private static WorkerWorkspaceSession FakeSession(FakeFileAccess files) => new(new WorkerSessionSetup("worker-test",
        new FleetWorkerWorkspaceConfig("worker.example.test", "fleet-test", "C:/fleet-test/key", "SHA256:synthetic-host-key",
            "/tmp/fleet-test/workspaces", "linux"),
        "C:/fleet-test/project", TimeSpan.FromSeconds(1)), NullLogger.Instance, fileAccess: files);

    [Fact]
    public async Task Worker_edit_that_changes_nothing_returns_unchanged_without_writing()
    {
        var files = new FakeFileAccess();
        using WorkerWorkspaceSession session = FakeSession(files);
        string remote = session.RemoteRoot + "/src/app.js";
        files.Files[remote] = "const answer = 42;\n";

        string result = await session.EditFileAsync("src/app.js", "const answer = 42;", "const answer = 42;", null, default);

        Assert.Equal("Unchanged: this edit changes nothing in src/app.js (oldText and newText are the same, or the file already contains the new text). The file is as it was. Run the tests with run_command to see what actually fails, or read the file and change something else.", result);
        Assert.Equal(0, files.Writes);
        Assert.Equal("const answer = 42;\n", files.Files[remote]);
    }

    [Fact]
    public async Task Worker_write_with_the_same_content_returns_unchanged_without_writing()
    {
        var files = new FakeFileAccess();
        using WorkerWorkspaceSession session = FakeSession(files);
        string remote = session.RemoteRoot + "/src/app.js";
        files.Files[remote] = "const answer = 42;\n";

        string result = await session.WriteFileAsync("src/app.js", "const answer = 42;\n", default);

        Assert.Equal("Unchanged: src/app.js already has exactly this content; nothing was written. Run the tests with run_command to see what actually fails.", result);
        Assert.Equal(0, files.Writes);
        Assert.Equal("const answer = 42;\n", files.Files[remote]);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task A_long_file_round_trips_byte_for_byte_through_an_edit_of_one_line(bool crlf, bool bom)
    {
        // Longer than the read tool's 50,000 characters: the edit must work on the whole file, not on the cut-off text.
        string lineBreak = crlf ? "\r\n" : "\n";
        var lines = Enumerable.Range(0, 1000).Select(i => $"line {i:D4} " + new string('x', 52)).ToList();
        string original = (bom ? "\uFEFF" : string.Empty) + string.Join(lineBreak, lines) + lineBreak;
        lines[500] = "line 0500 changed";
        string expected = (bom ? "\uFEFF" : string.Empty) + string.Join(lineBreak, lines) + lineBreak;
        Assert.True(original.Length > 50_000);

        var files = new FakeFileAccess();
        using WorkerWorkspaceSession session = FakeSession(files);
        string remote = session.RemoteRoot + "/src/long.txt";
        files.Files[remote] = original;

        string result = await session.EditFileAsync("src/long.txt", "line 0500 " + new string('x', 52), "line 0500 changed", null, default);

        Assert.Equal("Edited src/long.txt: replaced 1 occurrence(s) in worker workspace worker-test.", result);
        Assert.Equal(expected, files.Files[remote]);
    }

    [Fact]
    public async Task Worker_edit_reports_the_closest_text_when_oldText_is_not_found()
    {
        var files = new FakeFileAccess();
        using WorkerWorkspaceSession session = FakeSession(files);
        string remote = session.RemoteRoot + "/src/app.js";
        files.Files[remote] = "alpha\nbeta\ngamma\n";

        string result = await session.EditFileAsync("src/app.js", "beta\nGAMMA", "x", null, default);

        Assert.StartsWith("Error: oldText was not found in src/app.js. The closest text starts at line 2:\n", result);
        Assert.Contains("\n3: gamma (differs from your line 2)\n", result);
        Assert.EndsWith("Copy the exact lines from here, or read_file the region.", result);
        Assert.Equal(0, files.Writes);
    }

    [Fact]
    public async Task Worker_edit_applies_a_unique_match_that_differs_only_in_trailing_whitespace()
    {
        var files = new FakeFileAccess();
        using WorkerWorkspaceSession session = FakeSession(files);
        string remote = session.RemoteRoot + "/src/app.js";
        files.Files[remote] = "const a = 1;  \nconst b = 2;\n";

        string result = await session.EditFileAsync("src/app.js", "const a = 1;\nconst b = 2;", "const a = 3;\nconst b = 2;", null, default);

        Assert.Equal("Edited src/app.js: replaced 1 occurrence(s) in worker workspace worker-test, matched after ignoring trailing whitespace.", result);
        Assert.Equal("const a = 3;\nconst b = 2;\n", files.Files[remote]);
    }

    [Fact]
    public async Task Worker_edit_refuses_a_trailing_whitespace_match_that_is_not_unique_and_leaves_the_file_alone()
    {
        var files = new FakeFileAccess();
        using WorkerWorkspaceSession session = FakeSession(files);
        string remote = session.RemoteRoot + "/src/app.js";
        const string original = "a \nb\na\t\nb\n";
        files.Files[remote] = original;

        string result = await session.EditFileAsync("src/app.js", "a\nb", "x", null, default);

        Assert.StartsWith("Error: oldText matches 2 places in src/app.js once trailing whitespace is ignored.", result);
        Assert.Equal(0, files.Writes);
        Assert.Equal(original, files.Files[remote]);
    }

    [Fact]
    public async Task Connect_configures_sftp_timeout_and_keep_alives_before_connecting()
    {
        string keyPath = Path.Combine(Path.GetTempPath(), $"fleet-test-{Guid.NewGuid():N}.pem");
        using RSA rsa = RSA.Create(2048);
        File.WriteAllText(keyPath, rsa.ExportRSAPrivateKeyPem());
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        Task accepted = Task.Run(async () =>
        {
            using TcpClient client = await listener.AcceptTcpClientAsync();
        });
        using var session = new WorkerWorkspaceSession(new WorkerSessionSetup("worker-a",
            new FleetWorkerWorkspaceConfig("localhost", "fleet-test", keyPath, "SHA256:synthetic-host-key",
                "/tmp/fleet-test/workspaces", "linux", Port: port),
            "C:/fleet-test/project", TimeSpan.FromSeconds(1)), NullLogger.Instance);

        try
        {
            Assert.ThrowsAny<Exception>(session.Connect);
            await accepted;

            var sftp = Assert.IsType<SftpClient>(typeof(WorkerWorkspaceSession)
                .GetField("_sftp", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(session));
            var ssh = Assert.IsType<SshClient>(typeof(WorkerWorkspaceSession)
                .GetField("_ssh", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(session));
            Assert.Equal(TimeSpan.FromMinutes(2), sftp.OperationTimeout);
            Assert.Equal(TimeSpan.FromSeconds(30), sftp.KeepAliveInterval);
            Assert.Equal(TimeSpan.FromSeconds(30), ssh.KeepAliveInterval);
        }
        finally
        {
            listener.Stop();
            File.Delete(keyPath);
        }
    }

    [Fact]
    public void Windows_sftp_link_checks_skip_the_drive_pseudo_directory()
    {
        string[] paths = WorkerWorkspacePath.PathsForLinkCheck(
            "/C:/fleet-test/workspaces/agentfleet/plans/canary/worker-a/project",
            "windows");

        Assert.Equal(
            ["/C:/fleet-test", "/C:/fleet-test/workspaces", "/C:/fleet-test/workspaces/agentfleet",
             "/C:/fleet-test/workspaces/agentfleet/plans", "/C:/fleet-test/workspaces/agentfleet/plans/canary",
             "/C:/fleet-test/workspaces/agentfleet/plans/canary/worker-a", "/C:/fleet-test/workspaces/agentfleet/plans/canary/worker-a/project"],
            paths);
    }

    [Fact]
    public void Linux_sftp_link_checks_walk_from_the_root()
    {
        string[] paths = WorkerWorkspacePath.PathsForLinkCheck("/home/agentfleet/workspaces/project", "linux");

        Assert.Equal(["/home", "/home/agentfleet", "/home/agentfleet/workspaces", "/home/agentfleet/workspaces/project"], paths);
    }

    [Fact]
    public void Maps_hub_absolute_windows_paths_into_the_staged_project()
    {
        string relative = WorkerWorkspacePath.RelativeToProject(
            @"C:\fleet-test\project\src\server\marketHours.ts",
            @"C:\fleet-test\project");

        Assert.Equal("src/server/marketHours.ts", relative);
    }

    [Fact]
    public void Maps_worker_absolute_paths_back_to_project_relative_paths()
    {
        string relative = WorkerWorkspacePath.RelativeToProject(
            "/home/agentfleet/workspaces/agentfleet/plans/abc/project/src/app.ts",
            @"C:\fleet-test\project",
            "/home/agentfleet/workspaces/agentfleet/plans/abc/project");

        Assert.Equal("src/app.ts", relative);
    }

    [Fact]
    public void C11_run_2_worker_native_project_path_resolves_against_the_sftp_root()
    {
        const string remoteRoot = "/C:/fleet-test/workspaces/agentfleet/plans/abc/worker-a/project";
        Assert.Equal(string.Empty, WorkerWorkspacePath.RelativeToProject(
            @"C:\fleet-test\workspaces\agentfleet\plans\abc\worker-a\project",
            @"C:\hub-project",
            remoteRoot));
        Assert.Equal("src/a.js", WorkerWorkspacePath.RelativeToProject(
            @"C:\fleet-test\workspaces\agentfleet\plans\abc\worker-a\project\src\a.js",
            @"C:\hub-project",
            remoteRoot));
    }

    [Theory]
    [InlineData(@"c:\fleet-test\workspaces\AGENTFLEET\plans\abc\worker-a\project\src\a.js")]
    [InlineData(@"C:\FLEET-TEST\WORKSPACES\agentfleet\plans\abc\worker-a\project\src\a.js")]
    public void Windows_project_path_comparison_ignores_drive_and_path_case(string modelPath)
    {
        Assert.Equal("src/a.js", WorkerWorkspacePath.RelativeToProject(
            modelPath,
            @"C:\hub-project",
            "/c:/FLEET-TEST/workspaces/agentfleet/plans/abc/worker-a/project"));
    }

    [Fact]
    public void Windows_sftp_spelling_of_a_model_path_matches_a_native_drive_root()
    {
        Assert.Equal("src/a.js", WorkerWorkspacePath.RelativeToProject(
            "/C:/fleet-test/workspaces/agentfleet/plans/abc/worker-a/project/src/a.js",
            @"C:\hub-project",
            @"C:\fleet-test\workspaces\agentfleet\plans\abc\worker-a\project"));
    }

    [Theory]
    [InlineData(@"C:\fleet-test\other\src\a.js")]
    [InlineData(@"D:\fleet-test\workspaces\agentfleet\plans\abc\worker-a\project\src\a.js")]
    public void Refuses_other_windows_folders_and_drives(string modelPath)
    {
        Assert.Throws<WorkerPathRefusedException>(() => WorkerWorkspacePath.RelativeToProject(
            modelPath,
            @"C:\hub-project",
            "/C:/fleet-test/workspaces/agentfleet/plans/abc/worker-a/project"));
    }

    [Fact]
    public void Windows_command_chains_run_through_cmd_with_powershell_safe_quoting()
    {
        string command = WorkerWorkspaceSession.BuildWindowsCommand(
            @"C:\worker workspace\project", "findstr /x OK result.txt && echo O'Brien");

        Assert.Equal(@"cmd.exe /d /s /c 'cd /d ""C:\worker workspace\project"" && findstr /x OK result.txt && echo O''Brien'", command);
    }

    [Fact]
    public void Windows_single_commands_keep_the_default_powershell_shell()
    {
        string command = WorkerWorkspaceSession.BuildWindowsCommand(@"C:\worker's workspace\project", "Get-Content seed.txt");

        Assert.Equal("Set-Location -LiteralPath 'C:\\worker''s workspace\\project' -ErrorAction Stop; [Environment]::CurrentDirectory = (Get-Location).ProviderPath; Get-Content seed.txt", command);
    }

    [Fact]
    public void Windows_powershell_commands_translate_the_sftp_drive_root()
    {
        string command = WorkerWorkspaceSession.BuildWindowsCommand("/C:/worker/workspaces/project", "Get-Content seed.txt");

        Assert.Equal("Set-Location -LiteralPath 'C:\\worker\\workspaces\\project' -ErrorAction Stop; [Environment]::CurrentDirectory = (Get-Location).ProviderPath; Get-Content seed.txt", command);
    }

    [Theory]
    [InlineData("../secrets.txt", @"C:\fleet-test\project")]
    [InlineData("src/../../secrets.txt", @"C:\fleet-test\project")]
    [InlineData("C:/test-user/.ssh/id_ed25519", @"C:\fleet-test\project")]
    [InlineData("/etc/shadow", "/home/fleet-test/project")]
    public void Refuses_paths_that_escape_the_project(string path, string hubRoot)
    {
        Assert.Throws<WorkerPathRefusedException>(() => WorkerWorkspacePath.RelativeToProject(path, hubRoot));
    }

    [Theory]
    [InlineData("nul")]
    [InlineData("NUL")]
    [InlineData("nul.txt")]
    [InlineData("src/con")]
    [InlineData("aux.js")]
    [InlineData("prn")]
    [InlineData("com1")]
    [InlineData("lpt9.log")]
    [InlineData("nul.")]
    [InlineData("nul ")]
    [InlineData("src/nul/index.js")]
    public void A_name_Windows_reserves_is_not_synced_from_a_worker_to_a_Windows_hub(string relativePath)
    {
        // A Linux worker can create it (a command ending "> nul" did); a Unix hub can hold it, a Windows hub cannot.
        Assert.Equal(!OperatingSystem.IsWindows(), WorkerWorkspaceSession.IsAllowedProjectFile(relativePath));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("nullable.js")]
    [InlineData("src/console.js")]
    [InlineData("auxiliary.txt")]
    [InlineData("com10")]
    [InlineData("lpt")]
    public void A_name_that_only_looks_like_a_reserved_one_is_synced(string relativePath)
    {
        Assert.True(WorkerWorkspaceSession.IsAllowedProjectFile(relativePath));
    }

    [Theory]
    [InlineData(".env", false)]
    [InlineData("src/.ssh/id_ed25519", false)]
    [InlineData("certs/dev.pem", false)]
    [InlineData(".npmrc", false)]
    [InlineData("AGENTS.md", false)]
    [InlineData("src/marketHours.ts", true)]
    public void Filters_private_files_from_worker_staging_and_prompt_context(string relativePath, bool allowed)
    {
        Assert.Equal(allowed, WorkerWorkspaceSession.IsAllowedProjectFile(relativePath));
    }

    [Fact]
    public void A_script_staged_on_a_linux_worker_keeps_the_right_to_run_and_arrives_whole()
    {
        string script = WriteHubFile("check.sh", "#!/bin/sh\necho ok\n", executable: true);

        (string Uploaded, List<(string Path, short Mode)> Modes) result = StageOne(script, linuxWorker: true);

        Assert.Equal("#!/bin/sh\necho ok\n", result.Uploaded);
        Assert.Equal([("/work/check.sh", (short)755)], result.Modes);
    }

    [Fact]
    public void A_plain_file_staged_on_a_linux_worker_is_left_as_the_upload_made_it()
    {
        string file = WriteHubFile("notes.txt", "hello\n", executable: false);

        (string Uploaded, List<(string Path, short Mode)> Modes) result = StageOne(file, linuxWorker: true);

        Assert.Equal("hello\n", result.Uploaded);
        Assert.Empty(result.Modes);
    }

    [Fact]
    public void An_empty_file_staged_on_a_linux_worker_is_not_taken_for_a_script()
    {
        string file = WriteHubFile("empty.txt", "", executable: false);

        (string Uploaded, List<(string Path, short Mode)> Modes) result = StageOne(file, linuxWorker: true);

        Assert.Equal("", result.Uploaded);
        Assert.Empty(result.Modes);
    }

    [Fact]
    public void A_windows_worker_never_gets_a_mode_change()
    {
        string script = WriteHubFile("check.sh", "#!/bin/sh\necho ok\n", executable: true);

        (string Uploaded, List<(string Path, short Mode)> Modes) result = StageOne(script, linuxWorker: false);

        Assert.Equal("#!/bin/sh\necho ok\n", result.Uploaded);
        Assert.Empty(result.Modes);
    }

    // A Windows hub has no execute bit, so a script is told by its "#!" line; a Unix hub's own mode decides.
    private string WriteHubFile(string name, string content, bool executable)
    {
        string path = Path.Combine(PlansDirectory, name);
        File.WriteAllText(path, content);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, executable ? UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute : UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        return path;
    }

    private static (string Uploaded, List<(string Path, short Mode)> Modes) StageOne(string source, bool linuxWorker)
    {
        string uploaded = "";
        var modes = new List<(string Path, short Mode)>();
        WorkerWorkspaceSession.UploadKeepingMode(
            new HubFileUpload(source, "/work/" + Path.GetFileName(source)), linuxWorker,
            (stream, _) => uploaded = new StreamReader(stream).ReadToEnd(),
            (path, mode) => modes.Add((path, mode)));
        return (uploaded, modes);
    }

    // Measured: a hub file that existed before and after was reported "path not found" for under a second right after the worker's
    // changes were written back, and the step was parked as an environment fault.
    private static readonly TimeSpan[] ThreePauses = [TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(2), TimeSpan.FromMilliseconds(3)];

    [Fact]
    public void A_hub_file_that_is_not_there_for_a_moment_is_opened_again_and_uploaded()
    {
        string source = Path.Combine(PlansDirectory, "late-" + Guid.NewGuid().ToString("N") + ".md");
        string uploaded = "";
        int sleeps = 0;

        WorkerWorkspaceSession.UploadKeepingMode(new HubFileUpload(source, "/work/late.md"), linuxWorker: false,
            (stream, _) => uploaded = new StreamReader(stream).ReadToEnd(), (_, _) => { },
            new HubFileOpenRetry(ThreePauses, _ => { sleeps++; File.WriteAllText(source, "# plan\n"); }));

        Assert.Equal("# plan\n", uploaded);
        Assert.Equal(1, sleeps);
    }

    [Fact]
    public void A_hub_file_that_never_appears_fails_after_the_last_attempt()
    {
        string source = Path.Combine(PlansDirectory, "never-" + Guid.NewGuid().ToString("N") + ".md");
        int sleeps = 0;

        Assert.ThrowsAny<IOException>(() => WorkerWorkspaceSession.UploadKeepingMode(new HubFileUpload(source, "/work/never.md"), linuxWorker: false,
            (_, _) => { }, (_, _) => { }, new HubFileOpenRetry(ThreePauses, _ => sleeps++)));

        Assert.Equal(ThreePauses.Length, sleeps);
    }

    [Fact]
    public void A_hub_file_error_that_is_not_a_missing_file_is_not_tried_again()
    {
        // Opening a folder as a file is refused for a reason waiting will not change.
        int sleeps = 0;

        Assert.Throws<UnauthorizedAccessException>(() => WorkerWorkspaceSession.UploadKeepingMode(new HubFileUpload(PlansDirectory, "/work/folder"), linuxWorker: false,
            (_, _) => { }, (_, _) => { }, new HubFileOpenRetry(ThreePauses, _ => sleeps++)));

        Assert.Equal(0, sleeps);
    }

    [Fact]
    public void Restart_reconciliation_accepts_an_unchanged_worker_snapshot()
    {
        PlanRecord plan = NewPlan(new PlanStepInput("recover", "detail", ["a.cs"], "dotnet build", "standard"));
        PlanStep step = plan.Steps.Single();
        var hashes = new Dictionary<string, string> { ["a.cs"] = "baseline" };

        WorkerWorkspaceRecoveryAnalysis result = WorkerWorkspaceSession.AnalyzeInterruptedFiles(plan, step, hashes, hashes, hashes);

        Assert.True(result.Safe);
        Assert.Empty(result.ChangedFiles);
        Assert.Empty(result.FilesToApply);
    }

    [Fact]
    public void Staged_worker_hashes_survive_as_private_plan_store_state()
    {
        PlanRecord plan = NewPlan(Step("recover"));
        var hashes = new Dictionary<string, string> { ["a.cs"] = "synthetic-hash" };

        Store.SaveWorkerBaseline(plan.Id, 1, 2, "worker-a", hashes);
        WorkerWorkspaceBaseline? saved = Store.GetWorkerBaseline(plan.Id, 1, 2);

        Assert.NotNull(saved);
        Assert.Equal("worker-a", saved.Machine);
        Assert.Equal(hashes, saved.Files);
        Store.DeleteWorkerBaseline(plan.Id, 1, 2);
        Assert.Null(Store.GetWorkerBaseline(plan.Id, 1, 2));
    }

    [Fact]
    public void Restart_reconciliation_recovers_declared_worker_edits_when_the_hub_is_unchanged()
    {
        PlanRecord plan = NewPlan(new PlanStepInput("recover", "detail", ["a.cs"], "dotnet build", "standard"));
        PlanStep step = plan.Steps.Single();
        var baseline = new Dictionary<string, string> { ["a.cs"] = "baseline" };
        var remote = new Dictionary<string, string> { ["a.cs"] = "worker-edit" };
        var hub = new Dictionary<string, string> { ["a.cs"] = "baseline" };

        WorkerWorkspaceRecoveryAnalysis result = WorkerWorkspaceSession.AnalyzeInterruptedFiles(plan, step, baseline, remote, hub);

        Assert.True(result.Safe);
        Assert.Equal(["a.cs"], result.ChangedFiles);
        Assert.Equal(["a.cs"], result.FilesToApply);
    }

    [Fact]
    public void Restart_reconciliation_blocks_conflicting_or_undeclared_worker_edits()
    {
        PlanRecord plan = NewPlan(new PlanStepInput("recover", "detail", ["a.cs"], "dotnet build", "standard"));
        PlanStep step = plan.Steps.Single();
        var baseline = new Dictionary<string, string> { ["a.cs"] = "baseline", ["b.cs"] = "baseline-b" };
        var remote = new Dictionary<string, string> { ["a.cs"] = "worker-edit", ["b.cs"] = "worker-edit-b" };
        var hub = new Dictionary<string, string> { ["a.cs"] = "hub-edit", ["b.cs"] = "baseline-b" };

        WorkerWorkspaceRecoveryAnalysis result = WorkerWorkspaceSession.AnalyzeInterruptedFiles(plan, step, baseline, remote, hub);

        Assert.False(result.Safe);
        Assert.Equal(["a.cs", "b.cs"], result.Conflicts);
        Assert.Empty(result.FilesToApply);
    }

    // worker's copy, the hub's copy (null: the hub no longer has the file), what the worker held at the last sync (null: none recorded)
    [Theory]
    [InlineData("w", "w", null, "Matches")]
    [InlineData("w", "w", "older", "Matches")]
    // The runner rolled a round back: the hub holds the older content, the worker is as it was synced.
    [InlineData("worse", "better", "worse", "Replace")]
    // The worker's file was changed after the last sync: that is unsynced work, whatever the hub holds.
    [InlineData("edited", "better", "worse", "Refuse")]
    // Nothing is known of the worker's copy (a restart): refuse, as before.
    [InlineData("worse", "better", null, "Refuse")]
    // The file is gone from the hub (a rollback to before it existed): removed only when it is as it was synced.
    [InlineData("worse", null, "worse", "Remove")]
    [InlineData("edited", null, "worse", "Refuse")]
    [InlineData("worse", null, null, "Refuse")]
    public void An_existing_worker_file_is_replaced_only_when_nobody_touched_it_since_the_last_sync(
        string worker, string? hub, string? lastSynced, string expected)
    {
        Assert.Equal(expected, WorkerWorkspaceSession.JudgeExistingWorkerFile(worker, hub, lastSynced).ToString());
    }

    [Theory]
    // A frozen file that differs from the hub copy is put back from it, even with no sync record: nothing unsynced can be lost.
    [InlineData("edited", "better", null, "Replace")]
    [InlineData("edited", "better", "worse", "Replace")]
    // A frozen file that already matches the hub copy is left as it is.
    [InlineData("better", "better", null, "Matches")]
    // A frozen file the hub no longer has is not replaced: refuse, as before.
    [InlineData("edited", null, null, "Refuse")]
    [InlineData("edited", null, "worse", "Refuse")]
    public void A_frozen_worker_file_that_differs_from_the_hub_copy_is_replaced_by_it(
        string worker, string? hub, string? lastSynced, string expected)
    {
        Assert.Equal(expected, WorkerWorkspaceSession.JudgeExistingWorkerFile(worker, hub, lastSynced, frozen: true).ToString());
    }

    [Theory]
    // The same inputs for a file that is not frozen keep the old answer: unknown unsynced work is refused.
    [InlineData("edited", "better", null, "Refuse")]
    [InlineData("edited", "better", "worse", "Refuse")]
    public void The_same_file_that_is_not_frozen_is_still_refused_when_it_differs_from_the_hub_copy(
        string worker, string? hub, string? lastSynced, string expected)
    {
        Assert.Equal(expected, WorkerWorkspaceSession.JudgeExistingWorkerFile(worker, hub, lastSynced, frozen: false).ToString());
    }
}
