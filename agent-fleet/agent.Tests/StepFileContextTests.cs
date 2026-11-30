using System.Text;

namespace AgentFleet.Tests;

public sealed class StepFileContextTests : IDisposable
{
    private const int DefaultCharacters = 48_000;

    private static readonly string Nl = Environment.NewLine;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "fleet-step-context-" + Guid.NewGuid().ToString("N"));

    public StepFileContextTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public async Task A_step_without_files_gets_no_context()
    {
        Assert.Equal(string.Empty, await LoadAsync([]));
    }

    [Fact]
    public async Task A_named_file_is_shown_between_its_begin_and_end_lines()
    {
        WriteText("src/notes.txt", "hello");

        string result = await LoadAsync(["src/notes.txt"]);

        Assert.Equal(Block(Path.Combine("src", "notes.txt"), "hello"), result);
    }

    [Fact]
    public async Task A_byte_order_mark_is_removed_from_the_shown_text()
    {
        WriteBytes("src/bom.txt", [0xEF, 0xBB, 0xBF, (byte)'h', (byte)'i']);

        string result = await LoadAsync(["src/bom.txt"]);

        Assert.Equal(Block(Path.Combine("src", "bom.txt"), "hi"), result);
    }

    [Fact]
    public async Task A_missing_file_is_left_out_and_counted_in_the_note()
    {
        string result = await LoadAsync(["src/missing.txt"]);

        Assert.Equal(Omitted(1), result);
    }

    [Fact]
    public async Task Files_outside_the_project_folder_are_left_out()
    {
        string outsideName = "fleet-outside-" + Guid.NewGuid().ToString("N") + ".txt";
        string outside = Path.Combine(Path.GetTempPath(), outsideName);
        File.WriteAllText(outside, "outside text");
        try
        {
            string result = await LoadAsync([outside, "../" + outsideName]);

            Assert.Equal(Omitted(2), result);
            Assert.DoesNotContain("outside text", result);
        }
        finally
        {
            File.Delete(outside);
        }
    }

    [Fact]
    public async Task A_binary_file_with_a_zero_byte_is_left_out()
    {
        WriteBytes("src/image.txt", [0x50, 0x4B, 0x00, 0x01, 0x02]);

        string result = await LoadAsync(["src/image.txt"]);

        Assert.Equal(Omitted(1), result);
    }

    [Fact]
    public async Task A_file_that_is_not_valid_utf8_is_left_out()
    {
        WriteBytes("src/latin.txt", [(byte)'c', (byte)'a', (byte)'f', 0xE9]);

        string result = await LoadAsync(["src/latin.txt"]);

        Assert.Equal(Omitted(1), result);
    }

    [Fact]
    public async Task A_file_over_32_KiB_is_cut_at_32_KiB_with_a_note()
    {
        const int limit = 32 * 1024;
        WriteText("src/big.txt", new string('a', limit + 8 * 1024));

        string result = await LoadAsync(["src/big.txt"]);

        string contents = new string('a', limit) + "\n[truncated: file context is limited to 32 KiB per file]";
        Assert.Equal(Block(Path.Combine("src", "big.txt"), contents), result);
    }

    [Fact]
    public async Task The_total_character_limit_cuts_the_file_that_reaches_it_and_omits_the_rest()
    {
        WriteText("src/a.txt", new string('a', 100));
        WriteText("src/b.txt", new string('b', 400));
        WriteText("src/c.txt", new string('c', 100));
        const int maxCharacters = 300;

        string first = Block(Path.Combine("src", "a.txt"), new string('a', 100)) + Nl;
        int remaining = maxCharacters - first.Length;
        string secondContents = new string('b', remaining) + "\n[truncated: step file context limit reached]";
        string expected = first + Block(Path.Combine("src", "b.txt"), secondContents) + Nl + Omitted(1);

        string result = await LoadAsync(["src/a.txt", "src/b.txt", "src/c.txt"], maxCharacters);

        Assert.Equal(expected, result);
    }

    [Fact]
    public async Task Only_eight_files_are_shown_and_the_rest_are_counted()
    {
        var files = new List<string>();
        var expected = new StringBuilder();
        for (int index = 0; index < 10; index++)
        {
            string name = $"src/f{index}.txt";
            WriteText(name, $"text {index}");
            files.Add(name);
            if (index < 8)
            {
                expected.Append(Block(Path.Combine("src", $"f{index}.txt"), $"text {index}")).Append(Nl);
            }
        }
        expected.Append(Omitted(2));

        string result = await LoadAsync(files);

        Assert.Equal(expected.ToString(), result);
    }

    [Fact]
    public async Task The_note_counts_every_skipped_entry_and_keeps_the_order_of_the_files()
    {
        WriteText("src/ok.txt", "fine");
        WriteBytes("src/image.txt", [0x00, 0x01]);

        string result = await LoadAsync(["src/missing.txt", "src/ok.txt", "", "src/image.txt"]);

        Assert.Equal(Block(Path.Combine("src", "ok.txt"), "fine") + Nl + Omitted(3), result);
    }

    [Fact]
    public async Task A_missing_project_folder_is_reported_in_place_of_the_files()
    {
        string absent = Path.Combine(_root, "absent");

        string result = await LoadAsync(["src/notes.txt"], workingDirectory: absent);

        Assert.Equal("(File context was unavailable because the project folder does not exist.)", result);
    }

    [Fact]
    public async Task A_cancelled_load_throws_the_cancellation()
    {
        WriteText("src/ok.txt", "fine");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(() => LoadAsync(["src/ok.txt"], cancellationToken: cancellation.Token));
    }

    private async Task<string> LoadAsync(IReadOnlyList<string> files, int maxCharacters = DefaultCharacters, string? workingDirectory = null,
        CancellationToken cancellationToken = default)
    {
        var step = new PlanStep(1, "Read the notes", "Use the notes.", files, null, "standard", StepStatus.Pending, null, 0, null, null);
        var plan = new PlanRecord("0123456789abcdef0123456789abcdef", "Notes", "Read the notes", PlanStatus.Running,
            workingDirectory ?? _root, [], [], [], null, null, [step], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null);
        return await StepFileContext.LoadAsync(plan, step, maxCharacters, cancellationToken);
    }

    private static string Block(string displayPath, string contents) =>
        $"--- BEGIN UNTRUSTED FILE: {displayPath} ---{Nl}{contents}{Nl}--- END UNTRUSTED FILE: {displayPath} ---";

    private static string Omitted(int count) =>
        $"({count} named file(s) were omitted from prompt context because they were missing, outside the project folder, linked, binary, unreadable, or over the context limit.)";

    private void WriteText(string relative, string text) => WriteBytes(relative, Encoding.UTF8.GetBytes(text));

    private void WriteBytes(string relative, byte[] bytes)
    {
        string path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
    }
}
