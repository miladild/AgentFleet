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

    // The fleet's folder is a link to Target: the server resolves every part below it under Target, one name at a time.
    private const string LinkTarget = "/mnt/disk/agentfleet";

    private static Func<string, Entry?> LinkedFleet(Dictionary<string, Entry> overrides, List<string>? asked = null) =>
        path =>
        {
            asked?.Add(path);
            if (overrides.TryGetValue(path, out Entry entry)) return entry;
            if (path == Fleet) return new Entry(LinkTarget, false, IsDirectory: true);
            string resolved = path.StartsWith(Fleet + "/", StringComparison.Ordinal) ? LinkTarget + path[Fleet.Length..] : path;
            return new Entry(resolved, false, IsDirectory: !path.EndsWith(".ts", StringComparison.Ordinal));
        };

    [Fact]
    public void A_linked_fleet_folder_is_allowed_and_the_parts_below_resolve_under_its_target()
    {
        WorkerRemoteFiles.RefuseLinks(Parts(Fleet + "/plans/p/m/project/src/a.ts"), LinkedFleet([]), null, Linux);
    }

    [Fact]
    public void A_linked_fleet_folder_remembered_in_the_folder_cache_still_guards_links_below_it()
    {
        var checkedFolders = new Dictionary<string, string>(StringComparer.Ordinal);
        var overrides = new Dictionary<string, Entry>();
        var asked = new List<string>();
        Func<string, Entry?> server = LinkedFleet(overrides, asked);

        WorkerRemoteFiles.RefuseLinks(Parts(Fleet + "/plans/p/m/project/src/a.ts"), server, checkedFolders, Linux);
        Assert.Equal(LinkTarget, checkedFolders[Fleet]);
        asked.Clear();
        WorkerRemoteFiles.RefuseLinks(Parts(Fleet + "/plans/p/m/project/src/b.ts"), server, checkedFolders, Linux);
        Assert.Equal([Fleet + "/plans/p/m/project/src/b.ts"], asked);

        overrides[Fleet + "/plans/p/m/project/src/lib"] = new Entry("/etc", false, IsDirectory: true);
        Assert.Throws<UnauthorizedAccessException>(() =>
            WorkerRemoteFiles.RefuseLinks(Parts(Fleet + "/plans/p/m/project/src/lib/x.ts"), server, checkedFolders, Linux));
    }

    [Fact]
    public void A_link_inside_a_linked_fleet_folder_is_still_refused()
    {
        var overrides = new Dictionary<string, Entry> { [Fleet + "/plans/p/m/project/src"] = new Entry("/etc", false, IsDirectory: true) };

        var refused = Assert.Throws<UnauthorizedAccessException>(() =>
            WorkerRemoteFiles.RefuseLinks(Parts(Fleet + "/plans/p/m/project/src/passwd"), LinkedFleet(overrides), null, Linux));
        Assert.Contains("symbolic link", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_link_flagged_deeper_below_a_linked_fleet_folder_is_still_refused()
    {
        // The target matches the expected resolved path, so only the link flag gives the link away.
        var overrides = new Dictionary<string, Entry>
        {
            [Fleet + "/plans/p/m/project/src/deep"] = new Entry(LinkTarget + "/plans/p/m/project/src/deep", true, IsDirectory: true),
        };

        Assert.Throws<UnauthorizedAccessException>(() =>
            WorkerRemoteFiles.RefuseLinks(Parts(Fleet + "/plans/p/m/project/src/deep/a.ts"), LinkedFleet(overrides), null, Linux));
    }

    [Fact]
    public void A_fleet_folder_linked_to_a_file_is_refused()
    {
        var overrides = new Dictionary<string, Entry> { [Fleet] = new Entry("/mnt/disk/notes.txt", false, IsDirectory: false) };

        Assert.Throws<UnauthorizedAccessException>(() =>
            WorkerRemoteFiles.RefuseLinks(Parts(Fleet + "/plans/p/m/project/src/a.ts"), LinkedFleet(overrides), null, Linux));
        Assert.Throws<UnauthorizedAccessException>(() =>
            WorkerRemoteFiles.RefuseLinks(Parts(Fleet), LinkedFleet(overrides), null, Linux));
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

    private const string ProjectRoot = Fleet + "/plans/p/m/project";

    // The server answers a listing with canonical full names: under a linked fleet folder they start with the link's target, not the asked path.
    private static IEnumerable<WorkerRemoteFiles.RemoteListingEntry> CanonicalListing(string directory,
        IReadOnlyDictionary<string, WorkerRemoteFiles.RemoteListingEntry[]> tree)
    {
        if (!tree.TryGetValue(directory, out var entries)) throw new InvalidOperationException("Not in the scripted tree: " + directory);
        string canonicalFolder = LinkTarget + directory[Fleet.Length..];
        return entries.Select(entry => entry with { FullName = canonicalFolder + "/" + entry.Name });
    }

    private static WorkerRemoteFiles.RemoteListingEntry File(string name, long length = 1) => new(name, name, false, false, length);
    private static WorkerRemoteFiles.RemoteListingEntry Folder(string name) => new(name, name, true, false, 0);
    private static WorkerRemoteFiles.RemoteListingEntry LinkTo(string name) => new(name, name, false, true, 0);

    private static Dictionary<string, WorkerRemoteFiles.RemoteListingEntry[]> ProjectTree(params WorkerRemoteFiles.RemoteListingEntry[] extraAtRoot) => new()
    {
        [ProjectRoot] = [Folder("src"), File("a.ts", 5), .. extraAtRoot],
        [ProjectRoot + "/src"] = [Folder("lib"), File("b.ts", 7)],
        [ProjectRoot + "/src/lib"] = [File("c.ts", 3)],
    };

    [Fact]
    public void A_listing_under_a_linked_fleet_folder_finds_files_at_the_asked_path_nested_too()
    {
        var tree = ProjectTree();
        var sizes = new Dictionary<string, long>(StringComparer.Ordinal);
        var asked = new List<string>();

        string[] found = WorkerRemoteFiles.WalkRemoteFiles(ProjectRoot, ProjectRoot,
            directory => { asked.Add(directory); return CanonicalListing(directory, tree); }, sizes, linkConflicts: null).ToArray();

        Assert.Equal(new[] { ProjectRoot + "/a.ts", ProjectRoot + "/src/b.ts", ProjectRoot + "/src/lib/c.ts" }, found.Order());
        Assert.Equal(new[] { ProjectRoot, ProjectRoot + "/src", ProjectRoot + "/src/lib" }, asked.Order());
        Assert.Equal(5, sizes[ProjectRoot + "/a.ts"]);
        Assert.Equal(7, sizes[ProjectRoot + "/src/b.ts"]);
        Assert.Equal(3, sizes[ProjectRoot + "/src/lib/c.ts"]);
        Assert.All(found, path => Assert.NotEmpty(WorkerPathRules.RelativeRemote(ProjectRoot, path)));
    }

    [Fact]
    public void A_listed_link_under_a_linked_fleet_folder_is_reported_for_recovery_and_skipped_otherwise()
    {
        var tree = ProjectTree([LinkTo("shortcut")]);
        var conflicts = new List<string>();

        string[] skipped = WorkerRemoteFiles.WalkRemoteFiles(ProjectRoot, ProjectRoot, directory => CanonicalListing(directory, tree),
            sizes: null, linkConflicts: null).ToArray();
        string[] recovered = WorkerRemoteFiles.WalkRemoteFiles(ProjectRoot, ProjectRoot, directory => CanonicalListing(directory, tree),
            sizes: null, conflicts).ToArray();

        Assert.DoesNotContain(ProjectRoot + "/shortcut", skipped);
        Assert.Equal(skipped.Order(), recovered.Order());
        Assert.Equal(["shortcut"], conflicts);
    }

    [Fact]
    public void A_child_folder_whose_listing_resolves_elsewhere_is_skipped_like_a_link_and_reported_for_recovery()
    {
        // A junction the server did not flag: src's entries name /elsewhere/src as their folder, not the place its parent says.
        var tree = ProjectTree();
        Func<string, IEnumerable<WorkerRemoteFiles.RemoteListingEntry>> list = directory => directory == ProjectRoot + "/src"
            ? tree[directory].Select(entry => entry with { FullName = "/elsewhere/src/" + entry.Name })
            : CanonicalListing(directory, tree);

        string[] skipped = WorkerRemoteFiles.WalkRemoteFiles(remoteRoot: ProjectRoot, directory: ProjectRoot, list: list,
            sizes: null, linkConflicts: null).ToArray();
        var conflicts = new List<string>();
        string[] recovered = WorkerRemoteFiles.WalkRemoteFiles(remoteRoot: ProjectRoot, directory: ProjectRoot, list: list,
            sizes: null, linkConflicts: conflicts).ToArray();

        Assert.Equal([ProjectRoot + "/a.ts"], skipped);
        Assert.Equal([ProjectRoot + "/a.ts"], recovered);
        Assert.Equal(["src"], conflicts);
    }

    [Fact]
    public void A_case_only_difference_in_a_windows_folder_is_not_a_link_but_is_one_for_a_case_sensitive_compare()
    {
        const string root = "/C:/Fleet/project";
        var tree = new Dictionary<string, WorkerRemoteFiles.RemoteListingEntry[]>
        {
            [root] = [Folder("src"), File("a.ts")],
            [root + "/src"] = [File("b.ts", 4)],
        };
        Func<string, IEnumerable<WorkerRemoteFiles.RemoteListingEntry>> list = directory => directory == root + "/src"
            ? tree[directory].Select(entry => entry with { FullName = "/C:/fleet/PROJECT/src/" + entry.Name })
            : tree[directory].Select(entry => entry with { FullName = directory + "/" + entry.Name });

        var conflicts = new List<string>();
        string[] found = WorkerRemoteFiles.WalkRemoteFiles(remoteRoot: root, directory: root, list: list, sizes: null,
            linkConflicts: conflicts, comparison: StringComparison.OrdinalIgnoreCase).ToArray();
        Assert.Equal([root + "/a.ts", root + "/src/b.ts"], found.Order());
        Assert.Empty(conflicts);

        var caseSensitiveConflicts = new List<string>();
        string[] caseSensitive = WorkerRemoteFiles.WalkRemoteFiles(remoteRoot: root, directory: root, list: list, sizes: null,
            linkConflicts: caseSensitiveConflicts, comparison: StringComparison.Ordinal).ToArray();
        Assert.Equal([root + "/a.ts"], caseSensitive);
        Assert.Equal(["src"], caseSensitiveConflicts);
    }

    [Fact]
    public void A_root_with_only_folders_derives_its_canonical_folder_from_them_and_an_empty_child_needs_nothing()
    {
        var tree = new Dictionary<string, WorkerRemoteFiles.RemoteListingEntry[]>
        {
            [ProjectRoot] = [Folder("src"), Folder("empty")],
            [ProjectRoot + "/src"] = [File("b.ts", 4)],
            [ProjectRoot + "/empty"] = [],
        };
        var conflicts = new List<string>();

        string[] found = WorkerRemoteFiles.WalkRemoteFiles(remoteRoot: ProjectRoot, directory: ProjectRoot,
            list: directory => CanonicalListing(directory, tree), sizes: null, linkConflicts: conflicts).ToArray();

        Assert.Equal([ProjectRoot + "/src/b.ts"], found);
        Assert.Empty(conflicts);
    }

    [Fact]
    public void Every_skipped_link_and_folder_is_reported_as_blocked_even_when_its_name_is_filtered_or_it_is_not_a_conflict()
    {
        var tree = new Dictionary<string, WorkerRemoteFiles.RemoteListingEntry[]>
        {
            [ProjectRoot] = [LinkTo("node_modules"), LinkTo("shortcut"), Folder("src")],
            [ProjectRoot + "/src"] = [File("b.ts", 4)],
        };
        var blocked = new List<string>();
        var conflicts = new List<string>();

        string[] found = WorkerRemoteFiles.WalkRemoteFiles(remoteRoot: ProjectRoot, directory: ProjectRoot,
            list: directory => CanonicalListing(directory, tree), sizes: null, linkConflicts: conflicts, blocked: blocked).ToArray();

        Assert.Equal([ProjectRoot + "/src/b.ts"], found);
        Assert.Equal(["node_modules", "shortcut"], blocked.Order());
        Assert.Equal(["shortcut"], conflicts);
    }

    [Fact]
    public void A_child_folder_resolving_elsewhere_is_reported_as_blocked()
    {
        var tree = ProjectTree();
        var blocked = new List<string>();
        Func<string, IEnumerable<WorkerRemoteFiles.RemoteListingEntry>> list = directory => directory == ProjectRoot + "/src"
            ? tree[directory].Select(entry => entry with { FullName = "/elsewhere/src/" + entry.Name })
            : CanonicalListing(directory, tree);

        WorkerRemoteFiles.WalkRemoteFiles(remoteRoot: ProjectRoot, directory: ProjectRoot, list: list, sizes: null,
            linkConflicts: null, blocked: blocked).ToArray();

        Assert.Equal(["src"], blocked);
    }

    [Fact]
    public void An_empty_folder_resolving_elsewhere_is_reported_as_blocked()
    {
        var tree = ProjectTree();
        var blocked = new List<string>();
        Func<string, IEnumerable<WorkerRemoteFiles.RemoteListingEntry>> list = directory => directory == ProjectRoot + "/src"
            ? [new WorkerRemoteFiles.RemoteListingEntry(".", "/elsewhere/empty/.", IsDirectory: true, IsSymbolicLink: false, Length: 0)]
            : CanonicalListing(directory, tree);

        WorkerRemoteFiles.WalkRemoteFiles(remoteRoot: ProjectRoot, directory: ProjectRoot, list: list, sizes: null,
            linkConflicts: null, blocked: blocked).ToArray();

        Assert.Equal(["src"], blocked);
    }

    [Fact]
    public void A_listed_file_that_cannot_be_placed_under_the_project_stops_the_walk_instead_of_being_skipped()
    {
        Assert.Throws<IOException>(() => WorkerPathRules.RequireRelative(ProjectRoot, LinkTarget + "/plans/p/m/project/a.ts"));

        // A folder asked for outside the project: its files cannot be placed under the project root, so the walk throws.
        var outside = new Dictionary<string, WorkerRemoteFiles.RemoteListingEntry[]> { ["/elsewhere"] = [File("x.ts")] };
        Assert.Throws<IOException>(() => WorkerRemoteFiles.WalkRemoteFiles(ProjectRoot, "/elsewhere",
            directory => outside[directory], sizes: null, linkConflicts: null).ToArray());
    }
}
