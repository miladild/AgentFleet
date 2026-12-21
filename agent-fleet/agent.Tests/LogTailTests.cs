using System.Text;

namespace AgentFleet.Tests;

/// <summary>The log panel's tail reads back from the end of the file and must give the same lines as reading it whole.</summary>
public sealed class LogTailTests
{
    private static List<string> WholeFileTail(byte[] bytes, int count)
    {
        using var reader = new StreamReader(new MemoryStream(bytes));
        var lines = new List<string>();
        string? line;
        while ((line = reader.ReadLine()) is not null) lines.Add(line);
        return [.. lines.TakeLast(count)];
    }

    [Theory]
    [InlineData(10, 5)]
    [InlineData(150, 3_000)]
    [InlineData(1000, 40_000)]
    [InlineData(150, 120)]
    public void The_tail_matches_the_last_lines_of_the_whole_file(int count, int totalLines)
    {
        var text = new StringBuilder();
        for (int i = 0; i < totalLines; i++)
        {
            // Lines of varied length, some with characters that take several bytes, so lines and characters cross block edges.
            text.Append("2026-12-21 [INF] line ").Append(i).Append(' ').Append(new string('é', i % 97)).Append(i % 3 == 0 ? "\r\n" : "\n");
        }

        byte[] bytes = Encoding.UTF8.GetBytes(text.ToString());

        Assert.Equal(WholeFileTail(bytes, count), StatusEndpoints.TailLines(new MemoryStream(bytes), count));
    }

    [Fact]
    public void A_last_line_without_a_break_is_kept_and_an_empty_file_gives_no_lines()
    {
        byte[] bytes = Encoding.UTF8.GetBytes("one\ntwo\nthree");

        Assert.Equal(["two", "three"], StatusEndpoints.TailLines(new MemoryStream(bytes), 2));
        Assert.Empty(StatusEndpoints.TailLines(new MemoryStream([]), 10));
    }

    [Fact]
    public void A_byte_order_mark_at_the_start_is_not_part_of_the_first_line()
    {
        byte[] bytes = [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes("first\nsecond\n")];

        Assert.Equal(["first", "second"], StatusEndpoints.TailLines(new MemoryStream(bytes), 10));
    }
}
