namespace AgentFleet.Tests;

public sealed class TextHelperTests
{
    [Theory]
    [InlineData("\u001b[31mred\u001b[39m", "red")]
    [InlineData("\u001b[1;32mbold green\u001b[0m", "bold green")]
    [InlineData("\u001b[?25lhidden cursor\u001b[?25h", "hidden cursor")]
    [InlineData("\u001b[2Kcleared line", "cleared line")]
    [InlineData("plain text\nsecond line", "plain text\nsecond line")]
    [InlineData("", "")]
    public void StripAnsi_removes_every_control_sequence_and_keeps_the_rest(string input, string expected) =>
        Assert.Equal(expected, TestOutputText.StripAnsi(input));

    [Fact]
    public void StripAnsi_reads_null_as_empty() => Assert.Equal(string.Empty, TestOutputText.StripAnsi(null));

    [Fact]
    public void StripAnsi_keeps_a_lone_escape_that_starts_no_sequence() =>
        Assert.Equal("\u001bx", TestOutputText.StripAnsi("\u001bx"));

    [Theory]
    [InlineData("", 5, "")]
    [InlineData("abcde", 5, "abcde")]
    [InlineData("abcdef", 5, "abcde...")]
    public void Cut_keeps_text_that_fits_and_adds_the_suffix_after_the_limit(string text, int limit, string expected) =>
        Assert.Equal(expected, TextClip.Cut(text, limit));

    [Theory]
    [InlineData("abcdefgh", 6, "abc...")]
    [InlineData("abcdef", 6, "abcdef")]
    public void Cut_with_the_suffix_inside_the_limit_never_exceeds_it(string text, int limit, string expected) =>
        Assert.Equal(expected, TextClip.Cut(text, limit, suffixInsideLimit: true));

    [Fact]
    public void Cut_with_an_empty_suffix_only_cuts() => Assert.Equal("abc", TextClip.Cut("abcdef", 3, ""));

    [Fact]
    public void Cut_with_a_marker_suffix_appends_it_unchanged() =>
        Assert.Equal("abc\n[the rest is cut]", TextClip.Cut("abcdef", 3, "\n[the rest is cut]"));

    [Fact]
    public void Cut_can_trim_trailing_space_before_the_suffix() =>
        Assert.Equal("ab...", TextClip.Cut("ab   cdef", 4, trimEnd: true));
}
