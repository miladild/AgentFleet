using Entry = AgentFleet.WorkerRemoteFiles.RemoteEntry;
using Rules = AgentFleet.WorkerRemoteFiles.LinkRules;

namespace AgentFleet.Tests;

/// <summary>
/// The worker path check and the refresh's upload choice. The server answers are scripted: the SFTP library resolves a path on
/// the server before describing it, so a link shows up as a part that resolves somewhere else, not as a link flag.
/// </summary>
public sealed class WorkerTransferTests
{
    private const string Fleet = "/home/fleet/ws/agentfleet";
    private static readonly Rules Linux = new("linux", Fleet);

    // Real folders: each path resolves to itself.
    private static Func<string, Entry?> Server(Dictionary<string, Entry> overrides, List<string>? asked = null, string? missingFrom = null) =>
        path =>
        {
            asked?.Add(path);
            if (missingFrom is not null && (path == missingFrom || path.StartsWith(missingFrom + "/", StringComparison.Ordinal))) return null;
            return overrides.TryGetValue(path, out Entry entry) ? entry : new Entry(path, false, IsDirectory: !path.EndsWith(".ts", StringComparison.Ordinal));
        };

    private static string[] Parts(string path) => WorkerWorkspacePath.PathsForLinkCheck(path, "linux");

    [Fact]
    public void A_path_of_real_folders_passes()
    {
        WorkerRemoteFiles.RefuseLinks(Parts(Fleet + "/plans/p/m/project/src/a.ts"), Server([]), null, Linux);
    }

    [Fact]
    public void A_link_inside_the_fleet_folder_is_refused_although_the_server_describes_its_target()
    {
        // project/src is a link to /etc: the server answers for /etc, a real folder, with no link flag.
        var server = Server(new() { [Fleet + "/plans/p/m/project/src"] = new Entry("/etc", false, true) });

        var refused = Assert.Throws<UnauthorizedAccessException>(() =>
            WorkerRemoteFiles.RefuseLinks(Parts(Fleet + "/plans/p/m/project/src/passwd"), server, null, Linux));
        Assert.Contains("symbolic link", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_link_as_the_last_part_is_refused()
    {
        var server = Server(new() { [Fleet + "/plans/p/m/project/notes.ts"] = new Entry("/home/fleet/.ssh/id_ed25519", false, false) });

        Assert.Throws<UnauthorizedAccessException>(() =>
            WorkerRemoteFiles.RefuseLinks(Parts(Fleet + "/plans/p/m/project/notes.ts"), server, null, Linux));
    }

    [Fact]
    public void A_link_above_the_fleet_folder_is_the_owners_choice_and_passes()
    {
        // /home is a link to /usr/home: every part below resolves under /usr/home, one name at a time.
        var answers = new Dictionary<string, Entry>();
        foreach (string part in Parts(Fleet + "/plans/p/m/project/src/a.ts"))
            answers[part] = new Entry("/usr" + part, false, !part.EndsWith(".ts", StringComparison.Ordinal));

        WorkerRemoteFiles.RefuseLinks(Parts(Fleet + "/plans/p/m/project/src/a.ts"), Server(answers), null, Linux);
    }

    [Fact]
    public void A_link_flag_from_the_server_is_still_refused()
    {
        var server = Server(new() { [Fleet + "/plans/p/m/project/dangling"] = new Entry(Fleet + "/plans/p/m/project/dangling", true, false) });

        Assert.Throws<UnauthorizedAccessException>(() =>
            WorkerRemoteFiles.RefuseLinks(Parts(Fleet + "/plans/p/m/project/dangling"), server, null, Linux));
    }

    [Fact]
    public void A_file_in_the_middle_of_a_path_is_refused()
    {
        Assert.Throws<UnauthorizedAccessException>(() =>
            WorkerRemoteFiles.RefuseLinks(Parts(Fleet + "/plans/p/m/project/a.ts/b"), Server([]), null, Linux));
    }

    [Fact]
    public void A_missing_part_ends_the_walk_without_asking_about_the_parts_below()
    {
        var asked = new List<string>();
        WorkerRemoteFiles.RefuseLinks(Parts(Fleet + "/plans/p/m/project/new/deeper/a.ts"),
            Server([], asked, missingFrom: Fleet + "/plans/p/m/project/new"), null, Linux);

        Assert.Equal(Fleet + "/plans/p/m/project/new", asked[^1]);
    }

    [Fact]
    public void Windows_names_compare_without_case()
    {
        const string fleet = "/C:/Fleet/agentfleet";
        var server = Server(new() { [fleet + "/plans"] = new Entry("/C:/fleet/AGENTFLEET/Plans", false, true) });

        WorkerRemoteFiles.RefuseLinks(WorkerWorkspacePath.PathsForLinkCheck(fleet + "/plans/a.ts", "windows"), path =>
            path == fleet + "/plans" ? new Entry("/C:/fleet/AGENTFLEET/Plans", false, true) : server(path), null, new Rules("windows", fleet));
    }

    [Fact]
    public void Remembered_folders_are_not_asked_about_again_and_still_catch_a_new_link_below_them()
    {
        var checkedFolders = new Dictionary<string, string>(StringComparer.Ordinal);
        var asked = new List<string>();
        var answers = new Dictionary<string, Entry>();
        Func<string, Entry?> server = Server(answers, asked);

        WorkerRemoteFiles.RefuseLinks(Parts(Fleet + "/plans/p/m/project/src/a.ts"), server, checkedFolders, Linux);
        int firstWalk = asked.Count;
        asked.Clear();
        WorkerRemoteFiles.RefuseLinks(Parts(Fleet + "/plans/p/m/project/src/b.ts"), server, checkedFolders, Linux);

        Assert.Equal(Parts(Fleet + "/plans/p/m/project/src/a.ts").Length, firstWalk);
        Assert.Equal([Fleet + "/plans/p/m/project/src/b.ts"], asked);

        answers[Fleet + "/plans/p/m/project/src/lib"] = new Entry("/etc", false, true);
        Assert.Throws<UnauthorizedAccessException>(() =>
            WorkerRemoteFiles.RefuseLinks(Parts(Fleet + "/plans/p/m/project/src/lib/x.ts"), server, checkedFolders, Linux));
    }

    [Fact]
    public void A_refresh_right_after_a_sync_skips_files_the_worker_already_holds()
    {
        var baseline = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["src/a.ts"] = "h1", ["src/b.ts"] = "h2" };

        Assert.False(WorkerHubSync.NeedsUpload(baselineIsWorkerCopy: true, baseline, "src/a.ts", "h1"));
        Assert.True(WorkerHubSync.NeedsUpload(baselineIsWorkerCopy: true, baseline, "src/b.ts", "h2-restored-on-hub"));
        Assert.True(WorkerHubSync.NeedsUpload(baselineIsWorkerCopy: true, baseline, "tests/frozen.test.ts", "h3"));
    }

    [Fact]
    public void Any_other_refresh_uploads_every_file()
    {
        var baseline = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["src/a.ts"] = "h1" };

        Assert.True(WorkerHubSync.NeedsUpload(baselineIsWorkerCopy: false, baseline, "src/a.ts", "h1"));
    }
}
