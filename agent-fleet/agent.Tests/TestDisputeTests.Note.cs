namespace AgentFleet.Tests;

/// <summary>Checks the failure key of a ruling (message plus position) and the shaping of the paragraph forwarded to the worker.</summary>
public sealed partial class TestDisputeTests
{
    private const string StatusFailure =
        "Exit code: 1\nAssertionError [ERR_ASSERTION]: Expected values to be strictly equal:\n\n503 !== 201\n\n    at TestContext.<anonymous> (test/api.test.ts:20:5)";

    private const string StatusFailureOtherNumbers =
        "Exit code: 1\nAssertionError [ERR_ASSERTION]: Expected values to be strictly equal:\n\n2 !== 1\n\n    at TestContext.<anonymous> (test/api.test.ts:20:9)";

    private const string StatusFailureOtherLine =
        "Exit code: 1\nAssertionError [ERR_ASSERTION]: Expected values to be strictly equal:\n\n2 !== 1\n\n    at TestContext.<anonymous> (test/api.test.ts:31:5)";

    /// <summary>The same message at the same position is one failure whatever the numbers in it.</summary>
    [Fact]
    public void The_same_message_at_the_same_position_is_the_same_failure()
    {
        Assert.Equal(RulingFailure.Line(StatusFailure), RulingFailure.Line(StatusFailureOtherNumbers));
        Assert.True(RulingFailure.StillApplies(RulingFailure.Line(StatusFailure), StatusFailureOtherNumbers));
    }

    /// <summary>The same message at another assertion is another failure.</summary>
    [Fact]
    public void The_same_message_at_another_position_is_a_different_failure()
    {
        Assert.NotEqual(RulingFailure.Line(StatusFailure), RulingFailure.Line(StatusFailureOtherLine));
        Assert.False(RulingFailure.StillApplies(RulingFailure.Line(StatusFailure), StatusFailureOtherLine));
    }

    /// <summary>A failure with no position in its text keeps the message alone as its key.</summary>
    [Fact]
    public void A_failure_without_a_position_has_no_position_in_its_key()
    {
        string? line = RulingFailure.Line("Exit code: 1\nError: expected 5 got 6");

        Assert.Equal("Error: expected # got #", line);
    }

    /// <summary>A position inside a dependency is not the failing assertion.</summary>
    [Fact]
    public void A_position_inside_a_dependency_is_skipped()
    {
        string? line = RulingFailure.Line("Error: boom\n    at run (node_modules/runner/index.js:9:1)\n    at test (test/a.test.ts:4:2)");

        Assert.Equal("Error: boom @ test/a.test.ts:4", line);
    }

    /// <summary>A failure line stored before positions were kept still matches the same message.</summary>
    [Fact]
    public void A_stored_line_without_a_position_still_matches_the_same_message()
    {
        string? stored = "AssertionError [ERR_ASSERTION]: Expected values to be strictly equal: # !== #";

        Assert.True(RulingFailure.StillApplies(stored, StatusFailureOtherLine));
    }

    /// <summary>A paragraph over the cap is cut at a sentence end that fits.</summary>
    [Fact]
    public void A_long_paragraph_is_cut_at_a_sentence_end()
    {
        string first = "The test expects the server to answer 201 after the first call.";
        string paragraph = first + " " + string.Concat(Enumerable.Repeat("The handler must also record the request before it answers. ", 10));

        string cut = RulingNote.ForWorker(paragraph, [], null);

        Assert.StartsWith(first, cut);
        Assert.True(cut.Length <= RulingNote.MaxCharacters, $"{cut.Length} characters");
        Assert.EndsWith(".", cut);
        Assert.DoesNotContain("...", cut);
    }

    /// <summary>A long sentence is cut at a word end, never inside a word, and with no ellipsis.</summary>
    [Fact]
    public void A_long_sentence_is_cut_at_a_word_boundary()
    {
        string paragraph = string.Join(' ', Enumerable.Range(0, 120).Select(index => "wordnumber" + index));

        string cut = RulingNote.ForWorker(paragraph, [], null);

        Assert.True(cut.Length <= RulingNote.MaxCharacters, $"{cut.Length} characters");
        Assert.All(cut.Split(' '), word => Assert.Matches("^wordnumber[0-9]+$", word));
        Assert.DoesNotContain("...", cut);
        Assert.DoesNotContain("…", cut);
    }

    /// <summary>A short paragraph naming only the step's files is returned as it is.</summary>
    [Fact]
    public void A_short_paragraph_is_untouched()
    {
        const string paragraph = "The check fails at test/api.test.ts:20 because the handler in src/api.ts answers 503. It must answer 201.";

        Assert.Equal(paragraph, RulingNote.ForWorker(paragraph, ["src/api.ts"], StatusFailure));
    }

    /// <summary>A sentence that names a file of no relation to the step or the failure is removed; a step file stays.</summary>
    [Fact]
    public void A_foreign_path_is_removed_and_a_step_file_stays()
    {
        const string paragraph = "The handler in src/api.ts answers 503 where the test wants 201. The cause is src/legacy/session.ts from an earlier step.";

        string shaped = RulingNote.ForWorker(paragraph, ["src/api.ts"], "Exit code: 1\nExpected 201");

        Assert.Contains("src/api.ts", shaped);
        Assert.DoesNotContain("legacy", shaped);
        Assert.DoesNotContain("session.ts", shaped);
    }

    /// <summary>A file the failure text names is not foreign, and a plain word such as Node.js is not a file.</summary>
    [Fact]
    public void A_file_in_the_failure_text_stays_and_plain_words_are_not_files()
    {
        const string paragraph = "Under Node.js the assertion at test/api.test.ts:20 fails.";

        Assert.Equal(paragraph, RulingNote.ForWorker(paragraph, [], StatusFailure));
        Assert.Equal("Under Node.js it fails.", RulingNote.ForWorker("Under Node.js it fails.", [], null));
    }
}
