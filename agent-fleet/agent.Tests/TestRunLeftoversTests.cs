namespace AgentFleet.Tests;

/// <summary>
/// The files a test run leaves in the project folder are removed right after the run: the ones the run created (in the listing after
/// it and not before), except the folders and kinds of file that are never the run's to delete, and the files the plan names. Any
/// doubt, such as a listing that is missing or a path that leaves the folder, removes nothing and leaves the old rule in place.
/// </summary>
public sealed class TestRunLeftoversTests : IDisposable
{
    private readonly ScratchFolder _root = new("fleet-leftovers-");


    public void Dispose() => _root.Dispose();

    private string Full(string relative) => Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));

    private void Write(string relative) => ScratchPaths.WriteFile(_root, relative, "made by the run");

    [Fact]
    public void A_test_run_that_wrote_116_random_named_data_files_has_all_of_them_removed()
    {
        string[] before = ["src/app.ts"];
        string[] created = Enumerable.Range(0, 116).Select(_ => $"data/{Guid.NewGuid():N}.json").ToArray();
        foreach (string file in created) Write(file);

        LeftoverPlan plan = TestRunLeftovers.Plan(_root, before, [.. before, .. created], []);

        Assert.False(plan.Fallback);
        Assert.Null(plan.Reason);
        Assert.Equal(created.Order(StringComparer.Ordinal), plan.Remove.Order(StringComparer.Ordinal));
        IReadOnlyList<string> removed = TestRunLeftovers.Remove(_root, plan.Remove, before);
        Assert.Equal(116, removed.Count);
        Assert.All(created, file => Assert.False(File.Exists(Full(file))));
        Assert.False(Directory.Exists(Full("data")), "the folder the run made is empty now and goes too");
    }

    [Fact]
    public async Task The_batch_removal_hands_every_file_over_in_one_call_then_the_emptied_folders_in_one_more()
    {
        string[] before = ["src/app.ts", "data/old.json"];
        string[] created = [.. Enumerable.Range(0, 50).Select(index => $"data/{index}.json"), "out/deep/one.json"];
        foreach (string file in created) Write(file);
        Write("data/old.json");
        var calls = new List<(int Files, int Folders)>();

        IReadOnlyList<string> removed = await TestRunLeftovers.RemoveAsync(_root, [.. created, "data/old.json"], before, (files, folders, _) =>
        {
            calls.Add((files.Count, folders.Count));
            foreach (string path in files) File.Delete(path);
            foreach (string folder in folders) if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
            return Task.FromResult(files);
        }, default);

        Assert.Equal(created.Length, removed.Count);
        Assert.Equal(2, calls.Count);
        Assert.Equal((51, 0), calls[0]);
        Assert.Equal(0, calls[1].Files);
        Assert.True(File.Exists(Full("data/old.json")), "a file from before the run is never removed");
        Assert.True(Directory.Exists(Full("data")), "a folder that held a file before the run stays");
        Assert.False(Directory.Exists(Full("out")));
    }

    [Fact]
    public async Task The_batch_removal_skips_backslash_names_and_paths_outside_the_folder_before_the_batch_is_called()
    {
        var handed = new List<string>();

        IReadOnlyList<string> removed = await TestRunLeftovers.RemoveAsync(_root, ["a\\b.json", "../x.json", "ok.json"], [], (files, _, _) =>
        {
            handed.AddRange(files);
            return Task.FromResult<IReadOnlyList<string>>([]);
        }, default);

        Assert.Empty(removed);
        Assert.Equal([Full("ok.json")], handed);
    }

    [Theory]
    [InlineData("alerts-00a1155f-08f0-4b35-a906-c5c082b766ea.json")]
    [InlineData("test/tmp/alerts-00a1155f-08f0-4b35-a906-c5c082b766ea.json")]
    [InlineData("data/cache.tmp")]
    [InlineData("build/temp/out.json")]
    public void A_file_a_test_run_wrote_with_a_generated_id_or_into_a_tmp_folder_is_removed(string relative)
    {
        Write(relative);

        LeftoverPlan plan = TestRunLeftovers.Plan(_root, [], [relative], []);

        Assert.False(plan.Fallback);
        Assert.Equal([relative], plan.Remove);
    }

    [Fact]
    public void A_file_in_a_dotted_scratch_folder_is_removed_unless_the_plan_names_it()
    {
        string[] created = [".tmp-alerts-tests/alerts-one.json", ".tmp-alerts-tests/keep.json"];
        foreach (string file in created) Write(file);

        LeftoverPlan plan = TestRunLeftovers.Plan(_root, [], created, [Full(".tmp-alerts-tests/keep.json")]);

        Assert.False(plan.Fallback);
        Assert.Equal([".tmp-alerts-tests/alerts-one.json"], plan.Remove);
        Assert.Empty(TestRunLeftovers.Remove(_root, plan.Remove, [".tmp-alerts-tests/alerts-one.json"]));
        Assert.True(File.Exists(Full(".tmp-alerts-tests/alerts-one.json")), "a file that existed before the run is never removed");
    }

    [Fact]
    public void A_file_that_was_there_before_the_run_is_kept()
    {
        Write("keep.json");
        Write("new.json");

        LeftoverPlan plan = TestRunLeftovers.Plan(_root, ["keep.json"], ["keep.json", "new.json"], []);

        Assert.False(plan.Fallback);
        Assert.Equal(["new.json"], plan.Remove);
        Assert.Empty(TestRunLeftovers.Remove(_root, ["keep.json"], ["keep.json"]));
        Assert.True(File.Exists(Full("keep.json")));
    }

    [Theory]
    [InlineData("node_modules/left-pad/index.js")]
    [InlineData(".git/x")]
    [InlineData(".agent-fleet/run.json")]
    [InlineData("reports/build.log")]
    [InlineData("tsconfig.tsbuildinfo")]
    public void Dependency_folders_version_control_and_incidental_files_are_kept(string relative)
    {
        LeftoverPlan plan = TestRunLeftovers.Plan(_root, [], [relative], []);

        Assert.False(plan.Fallback);
        Assert.Empty(plan.Remove);
    }

    [Fact]
    public void A_file_the_plan_names_for_the_step_is_kept_and_so_is_a_file_in_a_folder_it_names()
    {
        LeftoverPlan plan = TestRunLeftovers.Plan(_root, [], ["out/report.json", "out/nested/extra.json", "scratch.json"],
            [Full("out/report.json"), Full("out")]);

        Assert.False(plan.Fallback);
        Assert.Equal(["scratch.json"], plan.Remove);
    }

    [Fact]
    public void More_than_500_files_to_remove_is_a_fallback_that_removes_nothing()
    {
        string[] created = Enumerable.Range(0, 501).Select(index => $"data/{index}.json").ToArray();

        LeftoverPlan plan = TestRunLeftovers.Plan(_root, [], created, []);

        Assert.True(plan.Fallback);
        Assert.Empty(plan.Remove);
        Assert.Contains("500", plan.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Exactly_500_files_to_remove_is_still_removed()
    {
        string[] created = Enumerable.Range(0, 500).Select(index => $"data/{index}.json").ToArray();

        LeftoverPlan plan = TestRunLeftovers.Plan(_root, [], created, []);

        Assert.False(plan.Fallback);
        Assert.Equal(500, plan.Remove.Count);
    }

    [Fact]
    public void A_listing_that_is_missing_after_the_run_is_a_fallback()
    {
        LeftoverPlan plan = TestRunLeftovers.Plan(_root, [], null, []);

        Assert.True(plan.Fallback);
        Assert.Empty(plan.Remove);
        Assert.NotNull(plan.Reason);
    }

    [Fact]
    public void A_listing_that_is_missing_before_the_run_is_a_fallback_too_because_every_file_would_look_new()
    {
        Write("mine.txt");

        LeftoverPlan plan = TestRunLeftovers.Plan(_root, null, ["mine.txt"], []);

        Assert.True(plan.Fallback);
        Assert.Empty(plan.Remove);
    }

    [Theory]
    [InlineData("../outside.json")]
    [InlineData("data/../../outside.json")]
    [InlineData("/outside/x.json")]
    [InlineData("\\\\server\\share\\x.json")]
    [InlineData("C:/outside/x.json")]
    [InlineData("data/x.json:stream")]
    public void A_path_that_is_absolute_or_leaves_the_project_is_a_fallback_that_removes_nothing(string relative)
    {
        Write("ok.json");

        LeftoverPlan plan = TestRunLeftovers.Plan(_root, [], ["ok.json", relative], []);

        Assert.True(plan.Fallback);
        Assert.Empty(plan.Remove);
        Assert.NotNull(plan.Reason);
        Assert.True(File.Exists(Full("ok.json")));
    }

    [Fact]
    public void A_folder_the_run_left_empty_is_removed_but_a_folder_that_held_a_file_before_the_run_is_not()
    {
        Write("keep/a.json");
        Write("keep/b.json");
        Write("data/new/x.json");

        LeftoverPlan plan = TestRunLeftovers.Plan(_root, ["keep/a.json"], ["keep/a.json", "keep/b.json", "data/new/x.json"], []);
        IReadOnlyList<string> removed = TestRunLeftovers.Remove(_root, plan.Remove, ["keep/a.json"]);

        Assert.Equal(["data/new/x.json", "keep/b.json"], removed.Order(StringComparer.Ordinal));
        Assert.False(Directory.Exists(Full("data")));
        Assert.True(File.Exists(Full("keep/a.json")));
        Assert.True(Directory.Exists(Full("keep")));
    }

    [Theory]
    [InlineData(".tmp-alerts-tests/alerts-one.json")]
    [InlineData("tmp/x.txt")]
    [InlineData("src/temp/deep/x.txt")]
    [InlineData("debug.json")]
    [InlineData("debug.js")]
    [InlineData("test3.json")]
    [InlineData("scratch12.txt")]
    [InlineData("src/debug2.ts")]
    [InlineData("test/alerts-00a1155f-08f0-4b35-a906-c5c082b766ea.json")]
    [InlineData("data-00a1155f08f04b35a906c5c082b766ea.csv")]
    [InlineData("out/run-1766000000123.log")]
    public void Scratch_files_are_picked_out_of_the_new_unlisted_files(string file)
    {
        Assert.Equal([file], TestRunLeftovers.ScratchFiles(_root, [file]));
    }

    [Theory]
    [InlineData("src/helper.ts")]
    [InlineData("test.json")]
    [InlineData("tests/a.test.ts")]
    [InlineData("scratch.js")]
    [InlineData("debugger.ts")]
    [InlineData("tmpl/a.txt")]
    [InlineData("node_modules/tmp/x.js")]
    [InlineData(".git/tmp/x")]
    [InlineData("../outside/tmp/x.txt")]
    [InlineData("tmp/../../x.txt")]
    [InlineData("/etc/tmp/x.txt")]
    [InlineData("src/data-00a1155f-08f0-4b35-a906-c5c082b766ea.ts")]
    [InlineData("test/alerts-12345.json")]
    [InlineData("node_modules/x/a-00a1155f-08f0-4b35-a906-c5c082b766ea.json")]
    public void Other_new_files_and_paths_outside_the_project_are_not_scratch(string file)
    {
        Assert.Empty(TestRunLeftovers.ScratchFiles(_root, [file]));
    }

    [Fact]
    public void Scratch_removal_empties_the_folder_but_keeps_a_file_that_was_there_before()
    {
        Write(".tmp-x/new.json");
        Write(".tmp-y/old.json");
        Write(".tmp-y/new.json");

        IReadOnlyList<string> removed = TestRunLeftovers.Remove(_root, TestRunLeftovers.ScratchFiles(_root, [".tmp-x/new.json", ".tmp-y/new.json"]), [".tmp-y/old.json"]);

        Assert.Equal(2, removed.Count);
        Assert.False(Directory.Exists(Full(".tmp-x")));
        Assert.True(File.Exists(Full(".tmp-y/old.json")));
    }

    [Fact]
    public void A_file_already_gone_is_skipped_without_an_error_and_a_folder_with_contents_is_never_removed()
    {
        Write("here.json");
        Write("folder/inner.json");

        IReadOnlyList<string> removed = TestRunLeftovers.Remove(_root, ["gone.json", "here.json", "folder"], []);

        Assert.Equal(["here.json"], removed);
        Assert.True(File.Exists(Full("folder/inner.json")));
    }

    [Fact]
    public void A_file_whose_name_holds_a_backslash_is_never_planned_or_removed_as_if_it_were_a_folder_step()
    {
        Write("src/index.ts");
        string[] before = ["src/index.ts"];

        LeftoverPlan plan = TestRunLeftovers.Plan(_root, before, [.. before, "src\\index.ts", "data/new.json"], []);

        Assert.False(plan.Fallback);
        Assert.Equal(["data/new.json"], plan.Remove);
        Assert.Empty(TestRunLeftovers.Remove(_root, ["src\\index.ts"], before));
        Assert.True(File.Exists(Full("src/index.ts")));
    }
}
