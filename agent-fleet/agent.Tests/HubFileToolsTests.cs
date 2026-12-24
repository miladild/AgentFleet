using System.Text;

namespace AgentFleet.Tests;

public sealed class HubFileToolsTests : IDisposable
{
    private readonly ScratchFolder _root = new("fleet-fs-tests-");


    public void Dispose() => _root.Dispose();

    private string Write(string relative, string content, Encoding? encoding = null)
    {
        string path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content, encoding ?? new UTF8Encoding(false));
        return path;
    }

    [Fact]
    public async Task EditFile_replaces_unique_text_and_reports_the_line()
    {
        string file = Write("a.txt", "one\ntwo\nthree\n");

        string result = await HubWorkspaceTools.Instance.EditFileAsync(file, "two", "TWO", null, default);

        Assert.Equal("one\nTWO\nthree\n", File.ReadAllText(file));
        Assert.Contains("line 2", result);
    }

    [Fact]
    public async Task EditFile_matches_multi_line_text_in_a_CRLF_file_when_the_model_sends_LF()
    {
        string file = Write("crlf.txt", "first\r\nsecond\r\nthird\r\n");

        string result = await HubWorkspaceTools.Instance.EditFileAsync(file, "first\nsecond", "1\n2", null, default);

        Assert.DoesNotContain("Error", result);
        Assert.Equal("1\r\n2\r\nthird\r\n", File.ReadAllText(file));
    }

    [Fact]
    public async Task EditFile_refuses_an_ambiguous_match_unless_replaceAll()
    {
        string file = Write("dup.txt", "x = 1\nx = 1\n");

        string refused = await HubWorkspaceTools.Instance.EditFileAsync(file, "x = 1", "x = 2", null, default);
        Assert.StartsWith("Error", refused);
        Assert.Contains("2 places", refused);
        Assert.Equal("x = 1\nx = 1\n", File.ReadAllText(file));

        string all = await HubWorkspaceTools.Instance.EditFileAsync(file, "x = 1", "x = 2", true, default);
        Assert.Contains("2 occurrences", all);
        Assert.Equal("x = 2\nx = 2\n", File.ReadAllText(file));
    }

    [Fact]
    public async Task EditFile_reports_missing_text_missing_file_and_no_op_edits()
    {
        string file = Write("b.txt", "hello\n");

        Assert.Contains("not found", await HubWorkspaceTools.Instance.EditFileAsync(file, "absent", "x", null, default));
        Assert.StartsWith("Error: file not found", await HubWorkspaceTools.Instance.EditFileAsync(Path.Combine(_root, "nope.txt"), "a", "b", null, default));
        Assert.Equal(
            $"Unchanged: this edit changes nothing in {file} (oldText and newText are the same, or the file already contains the new text). The file is as it was. Run the tests with run_command to see what actually fails, or read the file and change something else.",
            await HubWorkspaceTools.Instance.EditFileAsync(file, "hello", "hello", null, default));
        Assert.Contains("must not be empty", await HubWorkspaceTools.Instance.EditFileAsync(file, "", "x", null, default));
        Assert.Equal("hello\n", File.ReadAllText(file));
    }

    [Fact]
    public async Task EditFile_applies_a_unique_match_that_differs_only_in_trailing_whitespace()
    {
        string file = Write("trail.txt", "one  \ntwo\nthree\n");

        string result = await HubWorkspaceTools.Instance.EditFileAsync(file, "one\ntwo", "1\n2", null, default);

        Assert.Equal("1\n2\nthree\n", File.ReadAllText(file));
        Assert.Equal($"Edited {file}: replaced 1 occurrence at line 1, matched after ignoring trailing whitespace.", result);
    }

    [Fact]
    public async Task EditFile_keeps_CRLF_line_breaks_when_the_trailing_whitespace_match_applies()
    {
        string file = Write("trail-crlf.txt", "first  \r\nsecond\r\nthird\r\n");

        await HubWorkspaceTools.Instance.EditFileAsync(file, "first\nsecond", "1\n2", null, default);

        Assert.Equal("1\r\n2\r\nthird\r\n", File.ReadAllText(file));
    }

    [Fact]
    public async Task EditFile_does_not_ignore_indentation_and_says_where_the_closest_text_is()
    {
        string file = Write("indent.py", "def f():\n    return 1\n");

        string result = await HubWorkspaceTools.Instance.EditFileAsync(file, "def f():\n  return 1", "def f():\n  return 2", null, default);

        Assert.StartsWith($"Error: oldText was not found in {file}. The closest text starts at line 1:", result);
        Assert.Contains("\n2:     return 1 (differs from your line 2)\n", result);
        Assert.Equal("def f():\n    return 1\n", File.ReadAllText(file));
    }

    [Fact]
    public async Task EditFile_refuses_a_trailing_whitespace_match_that_is_not_unique()
    {
        string file = Write("ambiguous.txt", "a \nb\na \nb\n");

        string result = await HubWorkspaceTools.Instance.EditFileAsync(file, "a\nb", "x", null, default);

        Assert.Equal($"Error: oldText matches 2 places in {file} once trailing whitespace is ignored. Include more surrounding lines so it is unique.", result);
        Assert.Equal("a \nb\na \nb\n", File.ReadAllText(file));
    }

    [Fact]
    public async Task EditFile_not_found_reply_is_the_same_wording_as_the_worker_reply()
    {
        string file = Write("wording.txt", "alpha\nbeta\ngamma\n");

        string result = await HubWorkspaceTools.Instance.EditFileAsync(file, "beta\nGAMMA", "x", null, default);

        Assert.StartsWith($"Error: oldText was not found in {file}. The closest text starts at line 2:\n", result);
        Assert.EndsWith("Copy the exact lines from here, or read_file the region.", result);
        Assert.Equal("alpha\nbeta\ngamma\n", File.ReadAllText(file));
    }

    [Fact]
    public async Task WriteFile_with_the_same_content_reports_unchanged_without_touching_the_file()
    {
        string file = Write("same.txt", "same content\n");
        DateTime lastWrite = new(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(file, lastWrite);

        string result = await HubWorkspaceTools.Instance.WriteFileAsync(file, "same content\n", default);

        Assert.Equal($"Unchanged: {file} already has exactly this content; nothing was written. Run the tests with run_command to see what actually fails.", result);
        Assert.Equal(lastWrite, File.GetLastWriteTimeUtc(file));
        Assert.Equal("same content\n", File.ReadAllText(file));
    }

    [Fact]
    public async Task EditFile_keeps_a_UTF8_byte_order_mark()
    {
        string file = Write("bom.txt", "café\n", new UTF8Encoding(true));

        await HubWorkspaceTools.Instance.EditFileAsync(file, "café", "cafe", null, default);

        byte[] bytes = File.ReadAllBytes(file);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);
        Assert.Equal("cafe\n", Encoding.UTF8.GetString(bytes[3..]));
    }

    [Fact]
    public async Task EditFile_does_not_add_a_byte_order_mark_to_a_file_without_one()
    {
        string file = Write("package.json", "{\n  \"name\": \"café\"\n}\n");

        await HubWorkspaceTools.Instance.EditFileAsync(file, "\"name\"", "\"title\"", null, default);

        Assert.Equal("{\n  \"title\": \"café\"\n}\n", Encoding.UTF8.GetString(File.ReadAllBytes(file)));
    }

    [Fact]
    public async Task ReadFile_returns_a_line_range_with_a_header()
    {
        string file = Write("lines.txt", "l1\nl2\nl3\nl4\nl5\n");

        string slice = await HubWorkspaceTools.Instance.ReadFileAsync(file, 2, 4, default);

        Assert.StartsWith("[lines 2-4 of 6]", slice);
        Assert.Contains("l2\nl3\nl4", slice);
        Assert.DoesNotContain("l1", slice);
        Assert.DoesNotContain("l5", slice);
    }

    [Fact]
    public async Task ReadFile_without_a_range_returns_the_whole_file()
    {
        string file = Write("whole.txt", "abc");

        Assert.Equal("abc", await HubWorkspaceTools.Instance.ReadFileAsync(file, null, null, default));
    }

    [Fact]
    public void FindFiles_matches_names_and_paths_and_skips_dependency_folders()
    {
        Write("src/App.cs", "");
        Write("src/deep/Util.cs", "");
        Write("src/readme.md", "");
        Write("node_modules/pkg/index.cs", "");
        Write("bin/Debug/Out.cs", "");

        string byName = HubWorkspaceTools.Instance.FindFiles("*.cs", _root);
        Assert.Contains("src/App.cs", byName);
        Assert.Contains("src/deep/Util.cs", byName);
        Assert.DoesNotContain("node_modules", byName);
        Assert.DoesNotContain("bin/", byName);
        Assert.DoesNotContain("readme.md", byName);

        string byPath = HubWorkspaceTools.Instance.FindFiles("src/**/*.cs", _root);
        Assert.Contains("src/App.cs", byPath);
        Assert.Contains("src/deep/Util.cs", byPath);

        Assert.StartsWith("No files matching", HubWorkspaceTools.Instance.FindFiles("*.rs", _root));
    }

    [Fact]
    public void FindFiles_and_SearchFiles_on_the_hub_hide_secret_files_as_a_worker_does()
    {
        Write(".env", "TOKEN=secret\n");
        Write("config/id_rsa", "TOKEN key\n");
        Write("src/app.ts", "const TOKEN = 1;\n");

        Assert.Equal("src/app.ts", HubWorkspaceTools.Instance.FindFiles("**/*", _root));
        string search = HubWorkspaceTools.Instance.SearchFiles("TOKEN", _root, null, null);
        Assert.Contains("src/app.ts:1: const TOKEN = 1;", search);
        Assert.DoesNotContain(".env", search);
        Assert.DoesNotContain("id_rsa", search);
    }

    [Fact]
    public void A_walk_started_inside_a_hidden_folder_of_the_project_in_scope_lists_nothing_of_it()
    {
        Write("node_modules/pkg/index.js", "const TOKEN = 1;\n");
        Write(".git/config", "TOKEN = 1\n");
        Write(".ssh/known_hosts", "TOKEN host\n");
        Write("src/app.js", "const TOKEN = 1;\n");
        string modules = Path.Combine(_root, "node_modules");
        string git = Path.Combine(_root, ".git");

        using (HubProjectFolderScope.Push(_root))
        {
            Assert.StartsWith("No files matching", HubWorkspaceTools.Instance.FindFiles("**/*", modules));
            Assert.StartsWith("No files matching", HubWorkspaceTools.Instance.FindFiles("**/*", git));
            Assert.StartsWith("No files matching", HubWorkspaceTools.Instance.FindFiles("**/*", Path.Combine(_root, ".ssh")));
            Assert.StartsWith("No matches", HubWorkspaceTools.Instance.SearchFiles("TOKEN", modules, null, null));
            Assert.DoesNotContain("index.js", HubWorkspaceTools.Instance.ProjectOverview(modules, null));
            Assert.Equal("app.js", HubWorkspaceTools.Instance.FindFiles("*.js", Path.Combine(_root, "src")));
        }

        using (HubFrozenTestScope.Push(_root, []))
        {
            Assert.StartsWith("No matches", HubWorkspaceTools.Instance.SearchFiles("TOKEN", git, null, null));
        }
    }

    [Fact]
    public void Without_a_project_in_scope_a_walk_is_judged_from_the_folder_it_starts_in()
    {
        Write("node_modules/pkg/index.js", "const TOKEN = 1;\n");
        Write("node_modules/.env", "TOKEN=secret\n");
        string modules = Path.Combine(_root, "node_modules");

        Assert.Equal("pkg/index.js", HubWorkspaceTools.Instance.FindFiles("**/*", modules));
        Assert.DoesNotContain(".env", HubWorkspaceTools.Instance.SearchFiles("TOKEN", modules, null, null));
    }

    [Fact]
    public void A_walk_outside_the_project_in_scope_is_judged_from_the_folder_it_starts_in()
    {
        using var other = new ScratchFolder("fleet-fs-other-");
        string file = Path.Combine(other, "node_modules", "pkg", "index.js");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "x\n");

        using (HubProjectFolderScope.Push(_root))
        {
            Assert.Equal("pkg/index.js", HubWorkspaceTools.Instance.FindFiles("**/*", Path.Combine(other, "node_modules")));
        }
    }

    [Fact]
    public void FindFiles_reads_a_question_mark_as_one_character_inside_a_folder()
    {
        Write("src/a.ts", "");
        Write("src/ab.ts", "");

        Assert.Equal("src/a.ts", HubWorkspaceTools.Instance.FindFiles("src/?.ts", _root));
        Assert.StartsWith("No files matching", HubWorkspaceTools.Instance.FindFiles("src?a.ts", _root));
    }

    [Fact]
    public void SearchFiles_returns_path_line_text_and_honours_filters()
    {
        Write("a.cs", "class Foo {}\nvar x = 1;\n// TODO fix\n");
        Write("b.txt", "todo lowercase\n");
        Write("node_modules/dep.cs", "TODO in a dependency\n");
        File.WriteAllBytes(Path.Combine(_root, "blob.bin"), [0x54, 0x4F, 0x44, 0x4F, 0x00, 0x01]);

        string sensitive = HubWorkspaceTools.Instance.SearchFiles("TODO", _root, null, null);
        Assert.Contains("a.cs:3: // TODO fix", sensitive);
        Assert.DoesNotContain("b.txt", sensitive);
        Assert.DoesNotContain("node_modules", sensitive);
        Assert.DoesNotContain("blob.bin", sensitive);

        string insensitive = HubWorkspaceTools.Instance.SearchFiles("todo", _root, null, true);
        Assert.Contains("a.cs:3:", insensitive);
        Assert.Contains("b.txt:1:", insensitive);

        string onlyCs = HubWorkspaceTools.Instance.SearchFiles("todo", _root, "*.cs", true);
        Assert.Contains("a.cs", onlyCs);
        Assert.DoesNotContain("b.txt", onlyCs);
    }

    [Fact]
    public void SearchFiles_reports_bad_patterns_and_no_matches()
    {
        Write("a.txt", "hello\n");

        Assert.StartsWith("Error: pattern is not a valid regular expression", HubWorkspaceTools.Instance.SearchFiles("(unclosed", _root, null, null));
        Assert.StartsWith("No matches", HubWorkspaceTools.Instance.SearchFiles("zzz", _root, null, null));
        Assert.StartsWith("Error: path not found", HubWorkspaceTools.Instance.SearchFiles("x", Path.Combine(_root, "missing"), null, null));
    }

    [Fact]
    public void SearchFiles_stops_at_the_match_cap()
    {
        Write("many.txt", string.Join("\n", Enumerable.Repeat("needle", 500)));

        string result = HubWorkspaceTools.Instance.SearchFiles("needle", _root, null, null);

        Assert.Contains("stopped at 100 matches", result);
        Assert.Equal(100, result.Split('\n').Count(line => line.StartsWith("many.txt:")));
    }

    [Theory]
    [InlineData("a\nb\n", "a\nc", "a\nc\n")]
    [InlineData("a\r\nb\r\n", "a\nc", "a\r\nc\r\n")]
    [InlineData("a\r\nb", "a\nc", "a\r\nc")]
    [InlineData("a\nb", "a\nc", "a\nc")]
    [InlineData("a\n", "", "")]
    public async Task WriteFile_keeps_the_line_breaks_that_the_file_had(string before, string written, string expected)
    {
        string file = Write("breaks.txt", before);

        await HubWorkspaceTools.Instance.WriteFileAsync(file, written, default);

        Assert.Equal(expected, await File.ReadAllTextAsync(file));
    }
}
