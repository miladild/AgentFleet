namespace AgentFleet.Tests;

/// <summary>Checks that a ruling is verified against the failure text before its paragraph is forwarded.</summary>
public sealed partial class TestDisputeTestsEvidence : TestDisputeTestBase
{
    private const string ListedFailure = """
        FAIL src/copy.test.ts
          * copies the array without sharing items (src/copy.test.ts:42)
        Expected: 3, Received: 2
        """;

    /// <summary>A paragraph that quotes a listed test passes.</summary>
    [Theory]
    [InlineData("The test \"copies the array without sharing items\" fails because the copy is shallow.")]
    [InlineData("The assertion at src/copy.test.ts:42 expects three items.")]
    [InlineData("The check reports a failure in `src/COPY.test.ts:42`.")]
    public void A_paragraph_that_names_a_listed_test_is_supported(string paragraph)
    {
        Assert.True(RulingEvidence.Supports(paragraph, ListedFailure));
    }

    /// <summary>A paragraph that names only tests the check did not list is rejected.</summary>
    [Theory]
    [InlineData("The test `Slice_keeps_order` fails because indexOf is wrong.")]
    [InlineData("The test 'handles empty input' is the one that fails.")]
    [InlineData("See src/other.test.ts:7 for the failing assertion.")]
    public void A_paragraph_that_names_only_unlisted_tests_is_not_supported(string paragraph)
    {
        Assert.False(RulingEvidence.Supports(paragraph, ListedFailure));
    }

    /// <summary>A generic paragraph that names no test passes unchanged.</summary>
    [Fact]
    public void A_paragraph_that_names_no_test_is_supported()
    {
        Assert.True(RulingEvidence.Supports("The step says to refuse zero before the call is counted, and the code does not.", ListedFailure));
    }

    /// <summary>Naming one listed test and one unlisted test is enough.</summary>
    [Fact]
    public void A_paragraph_that_names_one_listed_and_one_unlisted_test_is_supported()
    {
        Assert.True(RulingEvidence.Supports("The test 'copies the array without sharing items' and `Other_test_name` both fail.", ListedFailure));
    }

    private const string WindowsFailure = """
        AssertionError: expected 99 to equal 90
            at Context.<anonymous> (F:\proj\tests\cart.test.ts:12:5)
        """;

    /// <summary>An apostrophe in "test's" or "doesn't" is not a quote, so it does not name a test.</summary>
    [Fact]
    public void An_apostrophe_after_the_word_test_does_not_name_a_test()
    {
        const string paragraph = "The test's expected total is right; the function doesn't apply the discount before tax.";

        Assert.Empty(RulingEvidence.NamedTests(paragraph));
        Assert.True(RulingEvidence.Supports(paragraph, ListedFailure));
    }

    /// <summary>A quoted code identifier is not a test name, and neither is a position in a source file.</summary>
    [Theory]
    [InlineData("The test is right: fix `cart.applyDiscount` so the discount is applied first.")]
    [InlineData("The test is right: the fix belongs at src/cart.ts:12 where the total is built.")]
    public void A_code_identifier_or_a_source_position_is_not_a_test_name(string paragraph)
    {
        Assert.Empty(RulingEvidence.NamedTests(paragraph));
        Assert.True(RulingEvidence.Supports(paragraph, ListedFailure));
    }

    /// <summary>A path with forward slashes matches the same path printed with backslashes.</summary>
    [Theory]
    [InlineData("The assertion at tests/cart.test.ts:12 expects 90.")]
    [InlineData(@"The assertion at tests\cart.test.ts:12 expects 90.")]
    public void Backslash_and_forward_slash_paths_match(string paragraph)
    {
        Assert.True(RulingEvidence.Supports(paragraph, WindowsFailure));
        Assert.True(RulingEvidence.Supports(paragraph.Replace('\\', '/'), WindowsFailure.Replace('\\', '/')));
    }

    /// <summary>With no failure text there is nothing to compare, so the paragraph is not held back.</summary>
    [Fact]
    public void Without_failure_text_a_paragraph_is_supported()
    {
        Assert.True(RulingEvidence.Supports("The test `Slice_keeps_order` fails.", null));
    }

    /// <summary>An answer that ended by its length cap is reported as cut off; one that stopped normally is not.</summary>
    [Theory]
    [InlineData("length", true)]
    [InlineData("stop", false)]
    [InlineData(null, false)]
    public void An_answer_that_ended_by_length_is_reported_as_cut_off(string? reason, bool expected)
    {
        var activity = new StepToolActivity();
        activity.RecordModelCall(new OllamaCallTiming(100, 1.0, 20, 1.0, 0.0, 2.0, reason));

        Assert.Equal(expected, activity.EndedByLength);
    }
}
