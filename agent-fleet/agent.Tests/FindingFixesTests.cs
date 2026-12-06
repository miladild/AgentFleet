using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;

namespace AgentFleet.Tests;

public sealed class FindingFixesTests
{
    [Fact]
    public void A_pathological_long_line_neither_throws_nor_hangs_the_hints()
    {
        string output = new string('x', 50) + "\n" + string.Concat(Enumerable.Repeat("✖ ", 60000)) + "\n";
        var stopwatch = Stopwatch.StartNew();

        IReadOnlyList<string> hints = KnownFailureHints.Select(output, new Dictionary<string, int>());

        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(3), stopwatch.Elapsed.ToString());
        Assert.NotNull(hints);
    }

    [Fact]
    public void A_pattern_that_times_out_counts_as_no_match()
    {
        var hint = new KnownFailureHint("slow", [new Regex(@"^(a+)+$", RegexOptions.None, TimeSpan.FromMilliseconds(1))], "x");

        Assert.False(hint.AppliesTo(new string('a', 40) + "!"));
    }

    [Fact]
    public void A_num_ctx_that_is_not_a_number_does_not_throw()
    {
        var bad = new ChatOptions { AdditionalProperties = new AdditionalPropertiesDictionary { ["num_ctx"] = "lots" } };
        var huge = new ChatOptions { AdditionalProperties = new AdditionalPropertiesDictionary { ["num_ctx"] = 1e20 } };
        var good = new ChatOptions { AdditionalProperties = new AdditionalPropertiesDictionary { ["num_ctx"] = 8192L } };

        Assert.Equal(-1, PrefixSample.NumCtxOf(bad));
        Assert.Equal(-1, PrefixSample.NumCtxOf(huge));
        Assert.Equal(8192, PrefixSample.NumCtxOf(good));
        Assert.Equal(-1, PrefixSample.NumCtxOf(null));
    }

    [Theory]
    [InlineData("src/data-1234567890.ts", false)]
    [InlineData("src/data-1234567890.tsx", false)]
    [InlineData("out/data-1234567890.json", true)]
    [InlineData("out/run-1234567890.tmp", true)]
    public void A_source_file_with_a_long_number_in_its_name_is_still_progress(string path, bool notProgress) =>
        Assert.Equal(notProgress, RepairLadder.IsNotProgress(path));
}
