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

    // A project at /p held in memory, named in replies as a worker names it: the path as given and the machine.
    private sealed class MemoryStorage : IFileToolStorage
    {
        private const string Root = "/p";
        private readonly HashSet<string> _links = new(StringComparer.Ordinal);

        public Dictionary<string, byte[]> Files { get; } = new(StringComparer.Ordinal);

        public string? Refusal { get; set; }

        public string Place => " in worker workspace w1";

        public MemoryStorage Add(string relative, string text)
        {
            Files[Root + "/" + relative] = Encoding.UTF8.GetBytes(text);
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

        public string? RefuseChange(string path) => Refusal;

        public void Audit(string tool)
        {
        }

        public Task<IDisposable> EnterAsync(CancellationToken cancellationToken) => Task.FromResult<IDisposable>(new MemoryStream());

        public IDisposable Enter() => new MemoryStream();

        public bool FileExists(string resolved) => Files.ContainsKey(resolved);

        public bool DirectoryExists(string resolved) => resolved == Root || Files.Keys.Any(file => file.StartsWith(resolved + "/", StringComparison.Ordinal));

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
