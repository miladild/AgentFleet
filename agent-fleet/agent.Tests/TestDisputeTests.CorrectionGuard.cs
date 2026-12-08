namespace AgentFleet.Tests;

/// <summary>Which test corrections the guard accepts before they are written: the file, its test names, its size and what it drops.</summary>
public sealed partial class TestDisputeTestsCorrectionGuard : TestDisputeTestBase
{
    [Fact]
    public void A_correction_that_keeps_every_name_and_fixes_the_value_is_accepted()
    {
        string corrected = LimitTestsText.Replace("{ }\n\n", "{ Assert.True(true); }\n\n", StringComparison.Ordinal);

        Assert.Null(TestRuling.Guard(FrozenFiles, [Limit(corrected)], [RejectsFailure]));
    }

    [Fact]
    public void A_correction_to_a_file_that_is_not_frozen_is_refused()
    {
        string? reason = TestRuling.Guard(FrozenFiles, [new TestFileText("tests/Other.cs", LimitTestsText)], [RejectsFailure]);

        Assert.NotNull(reason);
        Assert.Contains("frozen", reason);
    }

    [Fact]
    public void A_correction_to_a_frozen_file_that_holds_no_failing_test_is_refused()
    {
        TestFileText other = new("tests/OtherTests.cs", "public class OtherTests\n{\n    [Fact]\n    public void Holds_steady() { }\n}\n");

        string? reason = TestRuling.Guard([Frozen, other], [new TestFileText("tests/OtherTests.cs", "public class OtherTests { }\n")], [RejectsFailure]);

        Assert.NotNull(reason);
        Assert.Contains("failing", reason);
    }

    [Fact]
    public void A_correction_path_must_match_the_frozen_path_exactly()
    {
        string? reason = TestRuling.Guard(FrozenFiles, [new TestFileText("tests/limittests.cs", LimitTestsText)], [RejectsFailure]);

        Assert.NotNull(reason);
    }

    [Fact]
    public void An_empty_correction_is_refused()
    {
        Assert.NotNull(TestRuling.Guard(FrozenFiles, [Limit("   \n")], [RejectsFailure]));
        Assert.NotNull(TestRuling.Guard(FrozenFiles, [], [RejectsFailure]));
    }

    [Fact]
    public void A_correction_may_grow_to_twice_the_old_size_plus_4000_characters_and_no_more()
    {
        int limit = 2 * LimitTestsText.Length + 4000;
        string atLimit = LimitTestsText + new string('x', limit - LimitTestsText.Length);
        string overLimit = atLimit + "x";

        Assert.Null(TestRuling.Guard(FrozenFiles, [Limit(atLimit)], [RejectsFailure]));
        Assert.NotNull(TestRuling.Guard(FrozenFiles, [Limit(overLimit)], [RejectsFailure]));
    }

    [Fact]
    public void A_correction_that_drops_a_test_not_under_dispute_is_refused()
    {
        string corrected = LimitTestsText.Replace("    [Fact]\n    public void Accepts_at_limit() { }\n", string.Empty, StringComparison.Ordinal);

        string? reason = TestRuling.Guard(FrozenFiles, [Limit(corrected)], [RejectsFailure]);

        Assert.NotNull(reason);
        Assert.Contains("Accepts_at_limit", reason);
    }

    [Fact]
    public void A_correction_that_removes_at_most_the_line_limit_is_accepted_and_one_more_is_refused()
    {
        // 45 lines old: the limit is the larger of 10 and 30 percent of 45 (13.5 lines).
        string old = LongTest(40);
        string thirteen = LongTest(27);
        string fourteen = LongTest(26);

        Assert.Null(TestRuling.Guard([new TestFileText("tests/LimitTests.cs", old)], [new TestFileText("tests/LimitTests.cs", thirteen)], [RejectsFailure]));
        string? reason = TestRuling.Guard([new TestFileText("tests/LimitTests.cs", old)], [new TestFileText("tests/LimitTests.cs", fourteen)], [RejectsFailure]);

        Assert.NotNull(reason);
        Assert.Contains("the correction would change too much of the old file to be a correction", reason);
    }

    [Fact]
    public void A_file_over_the_comparison_limit_is_refused_as_too_large_to_compare()
    {
        string old = LongTest(4001);

        string? reason = TestRuling.Guard([new TestFileText("tests/LimitTests.cs", old)], [new TestFileText("tests/LimitTests.cs", old + "// one more\n")], [RejectsFailure]);

        Assert.NotNull(reason);
        Assert.Contains("too large to compare", reason);
    }

    [Fact]
    public void A_correction_may_drop_the_test_under_dispute()
    {
        string corrected = LimitTestsText.Replace("    [Fact]\n    public void Rejects_over_limit() { }\n\n", string.Empty, StringComparison.Ordinal);

        Assert.Null(TestRuling.Guard(FrozenFiles, [Limit(corrected)], [RejectsFailure]));
    }

    [Fact]
    public void A_correction_may_not_drop_a_passing_frozen_test_only_because_a_longer_failing_name_contains_it()
    {
        TestFileText frozen = new("tests/LimitTests.cs",
            "public class LimitTests\n{\n    [Fact]\n    public void Accepts_at_limit() { Assert.True(false); }\n\n" +
            "    [Fact]\n    public void Rejects_over_limit() { }\n}\n");
        string corrected = "public class LimitTests\n{\n    [Fact]\n    public void Accepts_at_limit() { Assert.True(true); }\n}\n";

        string? reason = TestRuling.Guard([frozen], [new TestFileText("tests/LimitTests.cs", corrected)],
            ["Failed LimitTests.Accepts_at_limit [1 ms]", "Failed LimitTests.Rejects_over_limit_twice [1 ms]"]);

        Assert.NotNull(reason);
        Assert.Contains("Rejects_over_limit", reason);
    }

    [Fact]
    public void A_correction_identical_to_the_old_file_is_refused_as_changing_nothing()
    {
        string? reason = TestRuling.Guard(FrozenFiles, [Limit(LimitTestsText)], [RejectsFailure]);

        Assert.NotNull(reason);
        Assert.Contains("nothing", reason);
    }
}
