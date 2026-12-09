using System.Text;

namespace AgentFleet.Tests;

// The file tools are one implementation for the hub and the workers; these tests run it on an in-memory storage that names
// paths and the machine as a worker does, and pin the behaviour the two used to disagree on.
public sealed class FileToolsTests
{
    private readonly MemoryStorage _storage = new();
    private readonly FileTools _tools;

    public FileToolsTests() => _tools = new FileTools(_storage);

    [Fact]
    public void Find_lists_sorted_paths_and_skips_links_secrets_and_dependency_folders()
    {
        _storage.Add("src/b.ts", "").Add("src/A.ts", "").Add("src/deep/c.ts", "").Add("node_modules/x/d.ts", "")
            .Add(".env.ts", "").Add("linked/e.ts", "").Link("linked");

        Assert.Equal("src/A.ts\nsrc/b.ts\nsrc/deep/c.ts", _tools.FindFiles("*.ts", null));
        Assert.Equal("src/A.ts\nsrc/b.ts\nsrc/deep/c.ts", _tools.FindFiles("src/**/*.ts", null));
        Assert.Equal("src/A.ts\nsrc/b.ts", _tools.FindFiles("src/?.ts", null));
        Assert.Equal("No files matching \"*.rs\" under . in worker workspace w1.", _tools.FindFiles("*.rs", null));
        Assert.Equal("Error: directory not found in worker workspace w1: missing", _tools.FindFiles("*.ts", "missing"));
    }

    [Fact]
    public void Find_stops_at_the_path_cap_and_says_so()
    {
        for (int i = 0; i < FileToolText.MaxFoundPaths + 5; i++) _storage.Add($"f{i:D3}.txt", "");

        string result = _tools.FindFiles("*.txt", null);

        Assert.EndsWith($"\n\n[showing the first {FileToolText.MaxFoundPaths} matches - narrow the pattern or path]", result);
        Assert.Equal(FileToolText.MaxFoundPaths, result.Split('\n').Count(line => line.StartsWith('f')));
    }

    [Fact]
    public void Search_reports_matches_with_a_header_and_skips_binary_files()
    {
        _storage.Add("a.cs", "class A\n  // TODO one   \n").Add("b.bin", "TODO\0").Add("src/c.cs", "TODO two\r\n");

        string result = _tools.SearchFiles("TODO", null, null, null);

        Assert.Equal("2 match(es) in 2 file(s) under . in worker workspace w1:\na.cs:2: // TODO one\nsrc/c.cs:1: TODO two", result);
    }

    [Fact]
    public void Search_of_one_file_names_the_file_and_a_missing_path_is_an_error()
    {
        _storage.Add("src/c.cs", "x\nneedle\n");

        Assert.Equal("1 match(es) in 1 file(s) under src/c.cs in worker workspace w1:\nc.cs:2: needle", _tools.SearchFiles("needle", "src/c.cs", null, null));
        Assert.Equal("Error: path not found in worker workspace w1: gone", _tools.SearchFiles("needle", "gone", null, null));
        Assert.Equal("No matches for /zzz/ under . in worker workspace w1.", _tools.SearchFiles("zzz", null, null, null));
    }

    [Fact]
    public void Search_refuses_an_empty_pattern_instead_of_matching_every_line()
    {
        _storage.Add("a.txt", "one\n");

        Assert.Equal("Error: pattern must not be empty.", _tools.SearchFiles("", null, null, null));
        Assert.StartsWith("Error: pattern is not a valid regular expression", _tools.SearchFiles("(", null, null, null));
    }

    [Fact]
    public void Search_cuts_a_long_line_and_stops_only_past_the_match_cap()
    {
        _storage.Add("exact.txt", string.Join("\n", Enumerable.Repeat("needle", FileToolText.MaxSearchMatches)))
            .Add("long.txt", "needle " + new string('x', 400));

        string exact = _tools.SearchFiles("needle", "exact.txt", null, null);
        string longLine = _tools.SearchFiles("needle", "long.txt", null, null);

        Assert.DoesNotContain("stopped at", exact);
        Assert.EndsWith("long.txt:1: needle " + new string('x', 233) + "...", longLine);
    }

    [Fact]
    public void List_shows_folders_first_then_files_each_in_name_order()
    {
        _storage.Add("b.txt", "").Add("A.txt", "").Add("zeta/x.txt", "").Add("Alpha/y.txt", "");

        Assert.Equal("Alpha/\nzeta/\nA.txt\nb.txt", _tools.ListDirectory("."));
        Assert.Equal("Error: directory not found in worker workspace w1: nope", _tools.ListDirectory("nope"));
    }

    [Fact]
    public async Task Read_cuts_long_text_with_a_note_on_how_to_read_the_rest()
    {
        _storage.Add("big.txt", new string('a', FileToolText.MaxReadCharacters + 10));

        string result = await _tools.ReadFileAsync("big.txt", null, null, default);

        Assert.EndsWith($"[truncated: big.txt is {FileToolText.MaxReadCharacters + 10} characters, showing the first {FileToolText.MaxReadCharacters}. Use startLine and endLine to read the rest.]", result);
        Assert.Equal("Error: file not found in worker workspace w1: none.txt", await _tools.ReadFileAsync("none.txt", null, null, default));
    }

    [Fact]
    public async Task Write_and_edit_name_the_path_and_the_machine()
    {
        Assert.Equal("Wrote 4 characters to src/new.txt in worker workspace w1", await _tools.WriteFileAsync("src/new.txt", "a\nb\n", default));
        Assert.Equal("Edited src/new.txt in worker workspace w1: replaced 1 occurrence at line 2.", await _tools.EditFileAsync("src/new.txt", "b", "c", null, default));
        Assert.Equal("Error: file not found in worker workspace w1: gone.txt. Use write_file to create a new file.", await _tools.EditFileAsync("gone.txt", "b", "c", null, default));
        Assert.Equal("Error: oldText must not be empty. Use write_file to create or fully replace a file.", await _tools.EditFileAsync("src/new.txt", "", "c", null, default));
    }

    [Fact]
    public async Task An_edit_keeps_the_byte_order_mark_and_leaves_the_line_breaks_it_does_not_touch()
    {
        // A file with mixed line breaks: only the edited text changes, the other lines keep the breaks they had.
        _storage.Files["/p/mixed.txt"] = [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("one\r\ntwo\r\nthree\nfour\r\n")];

        string reply = await _tools.EditFileAsync("mixed.txt", "two", "TWO", null, default);

        Assert.Equal("Edited mixed.txt in worker workspace w1: replaced 1 occurrence at line 2.", reply);
        Assert.Equal([0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("one\r\nTWO\r\nthree\nfour\r\n")], _storage.Files["/p/mixed.txt"]);
    }

    [Fact]
    public async Task A_refused_change_is_answered_before_the_file_is_touched()
    {
        _storage.Add("tests/a.test.ts", "fixed\n");
        _storage.Refusal = "frozen";

        Assert.Equal("frozen", await _tools.WriteFileAsync("tests/a.test.ts", "changed", default));
        Assert.Equal("frozen", await _tools.EditFileAsync("tests/a.test.ts", "fixed", "changed", null, default));
        Assert.Equal("fixed\n", Encoding.UTF8.GetString(_storage.Files["/p/tests/a.test.ts"]));
    }

    [Fact]
    public void Move_renames_a_file_and_names_both_paths_and_the_machine()
    {
        _storage.Add("a.txt", "one");

        Assert.Equal("Moved a.txt to lib/b.txt in worker workspace w1.", _tools.MoveFile("a.txt", "lib/b.txt", null));
        Assert.Equal("one", Encoding.UTF8.GetString(_storage.Files["/p/lib/b.txt"]));
        Assert.False(_storage.Files.ContainsKey("/p/a.txt"));
        Assert.Equal("Error: not found in worker workspace w1: a.txt", _tools.MoveFile("a.txt", "c.txt", null));
    }

    [Fact]
    public void A_file_moved_onto_a_folder_lands_inside_it()
    {
        // The hub put the file inside the folder; a worker tried to rename the file onto the folder's own path.
        _storage.Add("a.txt", "one").Add("lib/x.txt", "");

        Assert.Equal("Moved a.txt to lib/a.txt in worker workspace w1.", _tools.MoveFile("a.txt", "lib", null));
        Assert.Equal("one", Encoding.UTF8.GetString(_storage.Files["/p/lib/a.txt"]));
    }

    [Fact]
    public void An_existing_file_is_replaced_only_when_overwrite_is_true()
    {
        _storage.Add("a.txt", "new").Add("b.txt", "old");

        Assert.Equal("Error: b.txt already exists in worker workspace w1. Pass overwrite true to replace it (files only).", _tools.MoveFile("a.txt", "b.txt", null));
        Assert.Equal("old", Encoding.UTF8.GetString(_storage.Files["/p/b.txt"]));
        Assert.Equal("Moved a.txt to b.txt in worker workspace w1.", _tools.MoveFile("a.txt", "b.txt", true));
        Assert.Equal("new", Encoding.UTF8.GetString(_storage.Files["/p/b.txt"]));
    }

    [Fact]
    public void A_folder_is_never_replaced_and_never_replaces_a_file_even_with_overwrite()
    {
        // A worker used to delete the whole destination folder, contents and all, when overwrite was true.
        _storage.Add("src/a.txt", "a").Add("old/keep.txt", "keep").Add("file.txt", "f");

        string ontoFolder = _tools.MoveFile("src", "old", true);
        string ontoFile = _tools.MoveFile("src", "file.txt", true);

        Assert.Equal("Error: old already exists in worker workspace w1, and move_file replaces only a file with a file. Move or delete what is there first.", ontoFolder);
        Assert.StartsWith("Error: file.txt already exists", ontoFile);
        Assert.Equal(["/p/file.txt", "/p/old/keep.txt", "/p/src/a.txt"], _storage.Files.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_folder_moves_with_everything_in_it()
    {
        _storage.Add("src/a.txt", "a").Add("src/deep/b.txt", "b");

        Assert.Equal("Moved src to lib in worker workspace w1.", _tools.MoveFile("src", "lib", null));
        Assert.Equal(["/p/lib/a.txt", "/p/lib/deep/b.txt"], _storage.Files.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_move_onto_its_own_path_changes_nothing_and_a_case_only_rename_never_deletes_the_file()
    {
        // On a machine whose names ignore case the renamed file is "in the way" of itself; replacing it would delete it.
        var storage = new MemoryStorage(ignoreCase: true);
        var tools = new FileTools(storage);
        storage.Add("a.txt", "keep");

        Assert.Equal("Error: a.txt is already at that path in worker workspace w1; nothing was moved.", tools.MoveFile("a.txt", "a.txt", true));
        Assert.Equal("Moved a.txt to A.txt in worker workspace w1.", tools.MoveFile("a.txt", "A.txt", true));
        Assert.Equal("keep", Encoding.UTF8.GetString(Assert.Single(storage.Files).Value));
        Assert.Equal(0, storage.ReplacingMoves);
    }

    [Fact]
    public void A_failed_move_is_reported_not_thrown()
    {
        _storage.Add("a.txt", "one");
        _storage.FailMoves = true;

        Assert.Equal("Error: could not move a.txt in worker workspace w1: disk full", _tools.MoveFile("a.txt", "b.txt", null));
    }

    [Fact]
    public void Delete_removes_a_file_or_an_empty_folder_but_not_a_full_one()
    {
        // A worker used to answer a full folder with a shorter note and name every deletion the same way.
        _storage.Add("a.txt", "").Add("src/b.txt", "").Folder("empty");

        Assert.Equal("Deleted a.txt in worker workspace w1.", _tools.DeleteFile("a.txt"));
        Assert.Equal("Error: src in worker workspace w1 is a folder that is not empty. delete_file removes single files and empty folders only; " +
                     "delete the files inside it first, one by one, or leave the folder in place.", _tools.DeleteFile("src"));
        Assert.Equal("Deleted the empty folder empty in worker workspace w1.", _tools.DeleteFile("empty"));
        Assert.Equal("Error: not found in worker workspace w1: a.txt", _tools.DeleteFile("a.txt"));
        Assert.Equal(["/p/src/b.txt"], _storage.Files.Keys);
    }

    [Fact]
    public void The_project_folder_itself_is_never_moved_or_deleted()
    {
        _storage.Add("a.txt", "");

        Assert.Equal("Error: source must name the file or folder to move.", _tools.MoveFile(" ", "elsewhere", null));
        Assert.Equal("Error: move_file does not move the project folder itself.", _tools.MoveFile(".", "elsewhere", null));
        Assert.Equal("Error: path must name the file or folder to delete.", _tools.DeleteFile(""));
        Assert.Equal("Error: delete_file does not delete the project folder itself.", _tools.DeleteFile("."));
        Assert.Equal(["/p/a.txt"], _storage.Files.Keys);
    }

    [Fact]
    public void A_refused_move_or_delete_is_answered_before_anything_is_touched()
    {
        // What a move or a delete takes away gets the covering refusal (a path that names or holds a frozen file); what a move
        // writes gets the exact one, as a write does.
        _storage.Add("tests/a.test.ts", "fixed\n").Add("src/b.ts", "b");
        _storage.RemovalRefusal = path => path.StartsWith("tests", StringComparison.Ordinal) ? "frozen" : null;
        _storage.ChangeRefusal = path => path == "tests/a.test.ts" ? "frozen" : null;

        Assert.Equal("frozen", _tools.MoveFile("tests", "old_tests", null));
        Assert.Equal("frozen", _tools.MoveFile("src/b.ts", "tests/a.test.ts", true));
        Assert.Equal("frozen", _tools.DeleteFile("tests/a.test.ts"));
        Assert.Equal(["/p/src/b.ts", "/p/tests/a.test.ts"], _storage.Files.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_move_into_a_folder_that_holds_a_frozen_test_or_to_the_project_root_is_allowed()
    {
        // The destination used to get the covering check meant for what a move takes away, so a folder holding a frozen test and
        // the project root (which holds every file) refused every move into them.
        _storage.Add("tests/a.test.ts", "fixed\n").Add("src/b.ts", "b").Add("src/c.ts", "c").Add("src/d.ts", "d");
        _storage.Freeze("tests/a.test.ts");

        Assert.Equal("Moved src/b.ts to tests/b.ts in worker workspace w1.", _tools.MoveFile("src/b.ts", "tests", null));
        Assert.Equal("Moved src/c.ts to c.ts in worker workspace w1.", _tools.MoveFile("src/c.ts", ".", null));
        Assert.Equal("Moved src/d.ts to d.ts in worker workspace w1.", _tools.MoveFile("src/d.ts", " ", null));
        Assert.Equal(["/p/c.ts", "/p/d.ts", "/p/tests/a.test.ts", "/p/tests/b.ts"], _storage.Files.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_move_that_would_replace_a_frozen_test_is_refused_even_when_the_name_comes_from_the_source()
    {
        _storage.Add("tests/a.test.ts", "fixed\n").Add("src/a.test.ts", "changed").Add("src/e.ts", "e");
        _storage.Freeze("tests/a.test.ts");

        Assert.Equal(FrozenTestFiles.RefusalMessage, _tools.MoveFile("src/a.test.ts", "tests", true));
        Assert.Equal(FrozenTestFiles.RefusalMessage, _tools.MoveFile("src/e.ts", "./tests/a.test.ts", true));
        Assert.Equal(FrozenTestFiles.RefusalMessage, _tools.MoveFile("tests", "old_tests", null));
        Assert.Equal("fixed\n", Encoding.UTF8.GetString(_storage.Files["/p/tests/a.test.ts"]));
        Assert.Equal(0, _storage.ReplacingMoves);
    }

    [Fact]
    public void On_a_machine_whose_names_keep_case_a_rename_to_another_case_never_replaces_what_is_there()
    {
        // A folder renamed onto an existing empty folder of another case would replace that folder.
        var storage = new MemoryStorage(ignoreCase: false);
        var tools = new FileTools(storage);
        storage.Add("Lib/x.txt", "x").Folder("lib").Add("a.txt", "a").Add("A.txt", "other");

        Assert.Equal("Error: lib already exists in worker workspace w1, and move_file replaces only a file with a file. Move or delete what is there first.",
            tools.MoveFile("Lib", "lib", null));
        Assert.Equal("Error: A.txt already exists in worker workspace w1. Pass overwrite true to replace it (files only).", tools.MoveFile("a.txt", "A.txt", null));
        Assert.Equal("Moved a.txt to A.txt in worker workspace w1.", tools.MoveFile("a.txt", "A.txt", true));
        Assert.Equal(1, storage.ReplacingMoves);
        Assert.Equal("a", Encoding.UTF8.GetString(storage.Files["/p/A.txt"]));
    }

    [Fact]
    public void Storage_says_whether_its_names_ignore_case()
    {
        Assert.Equal(OperatingSystem.IsWindows() || OperatingSystem.IsMacOS(), new HubFileStorage().NamesIgnoreCase);
        using WorkerConnection windows = WorkerConnectionFor("windows");
        using WorkerConnection linux = WorkerConnectionFor("linux");
        Assert.True(windows.NamesIgnoreCase);
        Assert.False(linux.NamesIgnoreCase);
    }

    [Fact]
    public void A_worker_replace_falls_back_to_a_reversible_rename_and_keeps_the_old_file_when_the_move_fails()
    {
        // Deleting the old file first and then renaming lost it when the rename failed.
        var remote = new FakeRenames { PosixSupported = false, FailMoveOf = "/p/a.txt" };

        Assert.Throws<IOException>(() => WorkerFileStorage.Replace("/p/a.txt", "/p/b.txt", remote));

        Assert.Equal(["/p/a.txt", "/p/b.txt"], remote.Files.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("old", remote.Files["/p/b.txt"]);
        Assert.Equal("new", remote.Files["/p/a.txt"]);

        remote.FailMoveOf = null;
        WorkerFileStorage.Replace("/p/a.txt", "/p/b.txt", remote);
        Assert.Equal(["/p/b.txt"], remote.Files.Keys);
        Assert.Equal("new", remote.Files["/p/b.txt"]);
    }

    [Fact]
    public void A_worker_replace_uses_the_atomic_rename_when_the_server_has_it()
    {
        var remote = new FakeRenames { PosixSupported = true };

        WorkerFileStorage.Replace("/p/a.txt", "/p/b.txt", remote);

        Assert.Equal(["/p/b.txt"], remote.Files.Keys);
        Assert.Equal("new", remote.Files["/p/b.txt"]);
        Assert.Equal(0, remote.Deletes);
        Assert.Equal(0, remote.PlainRenames);
    }

    private static WorkerConnection WorkerConnectionFor(string platform) => new("w1",
        new FleetWorkerWorkspaceConfig("worker.example.test", "fleet-test", "/tmp/fleet-test/key", "SHA256:synthetic-host-key", "/tmp/fleet-test", platform),
        TimeSpan.FromSeconds(1));

    // A worker's renames held in memory: a.txt holds the new file, b.txt the one it replaces.
    private sealed class FakeRenames : IWorkerRenames
    {
        public Dictionary<string, string> Files { get; } = new(StringComparer.Ordinal) { ["/p/a.txt"] = "new", ["/p/b.txt"] = "old" };

        public bool PosixSupported { get; init; }

        public string? FailMoveOf { get; set; }

        public int Deletes { get; private set; }

        public int PlainRenames { get; private set; }

        public void PosixRename(string from, string to)
        {
            if (!PosixSupported) throw new NotSupportedException("Request 'posix-rename@openssh.com' is not supported.");
            Files[to] = Files[from];
            Files.Remove(from);
        }

        public void Rename(string from, string to)
        {
            if (from == FailMoveOf) throw new IOException("disk full");
            if (Files.ContainsKey(to)) throw new IOException("exists");
            PlainRenames++;
            Files[to] = Files[from];
            Files.Remove(from);
        }

        public void Delete(string path)
        {
            Deletes++;
            Files.Remove(path);
        }
    }

    [Fact]
    public void The_overview_shows_the_tree_folders_first_the_build_hints_and_the_readme()
    {
        // A worker used to show only a tree, files and folders mixed, with no counts, hints or readme; the hub followed links and
        // showed secret files by name.
        _storage.Add("src/index.js", "").Add("src/deep/deeper/x.js", "").Add("node_modules/left-pad/i.js", "")
            .Add(".env", "SECRET=1").Add("linked/e.js", "").Link("linked")
            .Add("package.json", """{ "name": "demo", "scripts": { "dev": "next dev", "test": "node --test" } }""")
            .Add("yarn.lock", "").Add("Makefile", "build:\n\tcc\ntest: build\n.PHONY: test\n")
            .Add("README.md", "# Demo\n\nA tiny demo project.\n");

        string overview = _tools.ProjectOverview(null, 2);

        string[] expectedTree =
        [
            ". in worker workspace w1 (folders 2 deep; " +
                $"{string.Join(", ", WorkerPathRules.SkippedDirectories.Order().Take(8))} and similar are skipped)",
            "src/",
            "  deep/ (0 files, 1 folders)",
            "  index.js",
            "linked (link)",
            "Makefile",
            "package.json",
            "README.md",
            "yarn.lock",
        ];
        Assert.StartsWith(string.Join('\n', expectedTree) + "\n\nHow to build and test, from the project files:\n", overview);
        Assert.EndsWith(
            "- package.json: yarn install, then yarn run <script>; scripts: dev, test\n- Makefile: make build, make test\n\nREADME.md begins: # Demo A tiny demo project.",
            overview);
    }

    [Fact]
    public void The_overview_says_when_the_tree_is_cut_and_names_a_missing_folder_or_a_file()
    {
        for (int i = 0; i < FileTools.MaxOverviewLines + 5; i++) _storage.Add($"f{i:D3}.txt", "");

        string overview = _tools.ProjectOverview(".", 1);

        Assert.Contains($"\n[tree cut at {FileTools.MaxOverviewLines} lines: use a smaller depth or look inside one folder]", overview);
        Assert.Equal(FileTools.MaxOverviewLines - 1, overview.Split('\n').Count(line => line.StartsWith('f')));
        Assert.Contains("- nothing recognised", overview);
        Assert.Equal("Error: folder not found in worker workspace w1: gone", _tools.ProjectOverview("gone", null));
        Assert.Equal("Error: f000.txt in worker workspace w1 is a file. Give the project's folder.", _tools.ProjectOverview("f000.txt", null));
    }

    // A project at /p held in memory, named in replies as a worker names it: the path as given and the machine.
    private sealed class MemoryStorage(bool ignoreCase = false) : IFileToolStorage
    {
        private const string Root = "/p";
        private readonly HashSet<string> _links = new(StringComparer.Ordinal);
        private readonly HashSet<string> _folders = new(StringComparer.Ordinal);

        public Dictionary<string, byte[]> Files { get; } = new(ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

        public string? Refusal { get; set; }

        public Func<string, string?> RemovalRefusal { get; set; } = _ => null;

        public Func<string, string?>? ChangeRefusal { get; set; }

        public bool NamesIgnoreCase => ignoreCase;

        public bool FailMoves { get; set; }

        public int ReplacingMoves { get; private set; }

        public string Place => " in worker workspace w1";

        public MemoryStorage Add(string relative, string text)
        {
            Files[Root + "/" + relative] = Encoding.UTF8.GetBytes(text);
            return this;
        }

        // Freezes test files the way a worker does: a write may not name one, and a move or a delete may not carry one away.
        public MemoryStorage Freeze(params string[] relatives)
        {
            PlanFrozenTestFile[] frozen = [.. relatives.Select(relative => new PlanFrozenTestFile(relative, ""))];
            ChangeRefusal = path =>
                FrozenTestFiles.Contains(frozen, WorkerWorkspacePath.RelativeToProject(path, Root), false) ? FrozenTestFiles.RefusalMessage : null;
            RemovalRefusal = path =>
                FrozenTestFiles.Covers(frozen, WorkerWorkspacePath.RelativeToProject(path, Root), false) ? FrozenTestFiles.RefusalMessage : null;
            return this;
        }

        public MemoryStorage Folder(string relative)
        {
            _folders.Add(Root + "/" + relative);
            return this;
        }

        public MemoryStorage Link(string relative)
        {
            _links.Add(Root + "/" + relative);
            return this;
        }

        public string Resolve(string? path) =>
            string.IsNullOrWhiteSpace(path) || path == "." ? Root : Root + "/" + path.Trim('/');

        public string Show(string? given, string resolved) => string.IsNullOrWhiteSpace(given) ? "." : given;

        public string? RefuseChange(string path) => ChangeRefusal is { } refusal ? refusal(path) : Refusal;

        public string? RefuseRemoval(string path) => RemovalRefusal(path);

        public void Move(string from, string to, bool replaceFile)
        {
            if (FailMoves) throw new IOException("disk full");
            if (replaceFile) ReplacingMoves++;
            if (Files.Remove(from, out byte[]? bytes))
            {
                Files[to] = bytes;
                return;
            }

            foreach (string file in Files.Keys.Where(file => file.StartsWith(from + "/", StringComparison.Ordinal)).ToList())
            {
                Files.Remove(file, out byte[]? moved);
                Files[to + file[from.Length..]] = moved!;
            }
        }

        public void Delete(string resolved, bool isDirectory)
        {
            if (!(isDirectory ? _folders.Remove(resolved) : Files.Remove(resolved))) throw new IOException("not there");
        }

        public void Audit(string tool)
        {
        }

        public Task<IDisposable> EnterAsync(CancellationToken cancellationToken) => Task.FromResult<IDisposable>(new MemoryStream());

        public IDisposable Enter() => new MemoryStream();

        public bool FileExists(string resolved) => Files.ContainsKey(resolved);

        public bool DirectoryExists(string resolved) => resolved == Root || _folders.Contains(resolved) ||
            Files.Keys.Any(file => file.StartsWith(resolved + "/", StringComparison.Ordinal));

        public async Task<string> ReadTextAsync(string resolved, CancellationToken cancellationToken)
        {
            using var reader = new StreamReader(new MemoryStream(Files[resolved]), detectEncodingFromByteOrderMarks: true);
            return await reader.ReadToEndAsync(cancellationToken);
        }

        public Task WriteTextAsync(string resolved, string content, CancellationToken cancellationToken)
        {
            Files[resolved] = Encoding.UTF8.GetBytes(content);
            return Task.CompletedTask;
        }

        public Task<byte[]?> ReadBytesAsync(string resolved, CancellationToken cancellationToken) =>
            Task.FromResult(Files.TryGetValue(resolved, out byte[]? bytes) ? bytes : null);

        public Task WriteBytesAsync(string resolved, byte[] contents, CancellationToken cancellationToken)
        {
            Files[resolved] = contents;
            return Task.CompletedTask;
        }

        public IReadOnlyList<FileToolEntry>? List(string directory)
        {
            string prefix = directory + "/";
            return
            [
                .. Files.Keys.Where(file => file.StartsWith(prefix, StringComparison.Ordinal))
                    .Select(file => file[prefix.Length..])
                    .Select(rest => (Name: rest.Split('/')[0], IsDirectory: rest.Contains('/')))
                    .Concat(_folders.Where(folder => folder.StartsWith(prefix, StringComparison.Ordinal) && !folder[prefix.Length..].Contains('/'))
                        .Select(folder => (Name: folder[prefix.Length..], IsDirectory: true)))
                    .Distinct()
                    .Select(entry => new FileToolEntry(entry.Name, prefix + entry.Name, entry.IsDirectory, _links.Contains(prefix + entry.Name))),
            ];
        }

        public byte[]? ReadSmallFile(string file, long maxBytes) =>
            Files.TryGetValue(file, out byte[]? bytes) && bytes.Length <= maxBytes ? bytes : null;

        public string Relative(string root, string file) => WorkerPathRules.RelativeRemote(root, file);

        public bool IsVisible(string root, string file) => WorkerPathRules.AllowedRelative(WorkerPathRules.RelativeRemote(Root, file));
    }
}
