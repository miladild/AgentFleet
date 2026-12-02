namespace AgentFleet.Tests;

public sealed partial class WorkerWorkspaceTests
{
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
}
