namespace AgentFleet.Tests;

public sealed class ModelLabLineReadingTests : IDisposable
{
    private const string Good = """{"messages":[{"role":"user","content":"hi"},{"role":"assistant","content":"hello"}]}""";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "model-lab-lines-" + Guid.NewGuid().ToString("N"));

    public ModelLabLineReadingTests()
    {
        Directory.CreateDirectory(_folder);
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public void Windows_line_endings_keep_the_line_numbers_and_a_missing_final_newline_still_counts_the_last_line()
    {
        string jsonl = Good + "\r\n\r\nnot json\r\n" + Good;

        (List<DatasetMessage[]> examples, List<DatasetLineError> errors) = ModelLabDatasetParser.ParseFile(jsonl);

        Assert.Equal(2, examples.Count);
        Assert.Equal(new List<int?> { 3 }, errors.Select(error => error.Line).ToList());
    }

    [Fact]
    public void Empty_input_has_no_examples_and_no_errors()
    {
        (List<DatasetMessage[]> examples, List<DatasetLineError> errors) = ModelLabDatasetParser.ParseFile(string.Empty);

        Assert.Empty(examples);
        Assert.Empty(errors);
    }

    [Fact]
    public void A_long_input_is_read_line_by_line_with_every_line_numbered()
    {
        var lines = new List<string>();
        for (int index = 0; index < 5000; index++)
        {
            lines.Add(index % 1000 == 999 ? "broken" : Good);
        }

        (List<DatasetMessage[]> examples, List<DatasetLineError> errors) = ModelLabDatasetParser.ParseFile(string.Join("\n", lines) + "\n");

        Assert.Equal(4995, examples.Count);
        Assert.Equal(new List<int?> { 1000, 2000, 3000, 4000, 5000 }, errors.Select(error => error.Line).ToList());
    }

    [Fact]
    public void Counting_lines_skips_blank_and_whitespace_lines_and_accepts_both_line_endings()
    {
        string path = Path.Combine(_folder, "results.jsonl");
        File.WriteAllText(path, "one\r\n\r\n   \ntwo\nthree\r\n\t\n");

        Assert.Equal(3, ModelLabComparisonService.CountLines(path, 0));
    }

    [Fact]
    public void A_missing_results_file_counts_as_zero_lines()
    {
        Assert.Equal(0, ModelLabComparisonService.CountLines(Path.Combine(_folder, "missing.jsonl"), 9));
    }

    [Fact]
    public void A_results_file_that_cannot_be_read_keeps_the_last_count_instead_of_showing_zero()
    {
        string path = Path.Combine(_folder, "locked.jsonl");
        File.WriteAllText(path, "one\ntwo\n");
        using var writer = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        Assert.Equal(7, ModelLabComparisonService.CountLines(path, 7));
    }

    [Fact]
    public void A_results_file_the_script_is_still_writing_is_counted_while_it_is_open()
    {
        string path = Path.Combine(_folder, "writing.jsonl");
        using var writer = new StreamWriter(new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite));
        writer.Write("one\ntwo\n");
        writer.Flush();

        Assert.Equal(2, ModelLabComparisonService.CountLines(path, 0));
    }
}
