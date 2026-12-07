namespace AgentFleet.Tests;

/// <summary>Checks the failure key of a ruling (message plus failing test name) and the shaping of the paragraph forwarded to the worker.</summary>
public sealed partial class TestDisputeTestsNote : TestDisputeTestBase
{
    private const string StatusFailure =
        "Exit code: 1\nAssertionError [ERR_ASSERTION]: Expected values to be strictly equal:\n\n503 !== 201\n\n    at TestContext.<anonymous> (test/api.test.ts:20:5)";

    private const string StatusFailureOtherNumbers =
        "Exit code: 1\nAssertionError [ERR_ASSERTION]: Expected values to be strictly equal:\n\n2 !== 1\n\n    at TestContext.<anonymous> (test/api.test.ts:20:9)";

    private const string NamedFailure =
        "Exit code: 1\n✖ poll fires alert (5011.2ms)\nError: timeout\n    at Timeout._onTimeout (test/alerts.test.ts:56:43)";

    private const string NamedFailureOtherLine =
        "Exit code: 1\n✖ poll fires alert (5013.9ms)\nError: timeout\n    at Timeout._onTimeout (test/alerts.test.ts:46:43)";

    private const string OtherTestFailure =
        "Exit code: 1\n✖ poll does not fire twice (5011.2ms)\nError: timeout\n    at Timeout._onTimeout (test/alerts.test.ts:56:43)";

    /// <summary>The same message is one failure whatever the numbers in it.</summary>
    [Fact]
    public void The_same_message_is_the_same_failure_whatever_its_numbers()
    {
        Assert.Equal(RulingFailure.Line(StatusFailure), RulingFailure.Line(StatusFailureOtherNumbers));
        Assert.True(RulingFailure.StillApplies(RulingFailure.Line(StatusFailure), StatusFailureOtherNumbers));
    }

    /// <summary>Editing the test moves its assertion to another line: the same test with the same error is the same failure.</summary>
    [Fact]
    public void The_same_test_and_message_at_another_line_is_the_same_failure()
    {
        Assert.Equal("Error: timeout | test: poll fires alert", RulingFailure.Line(NamedFailure));
        Assert.Equal(RulingFailure.Line(NamedFailure), RulingFailure.Line(NamedFailureOtherLine));
        Assert.True(RulingFailure.StillApplies(RulingFailure.Line(NamedFailure), NamedFailureOtherLine));
    }

    /// <summary>The same message in another test is another failure.</summary>
    [Fact]
    public void The_same_message_in_another_test_is_a_different_failure()
    {
        Assert.NotEqual(RulingFailure.Line(NamedFailure), RulingFailure.Line(OtherTestFailure));
        Assert.False(RulingFailure.StillApplies(RulingFailure.Line(NamedFailure), OtherTestFailure));
    }

    /// <summary>A test name is whitespace-normalised, its duration dropped, its digits blanked and its length capped.</summary>
    [Fact]
    public void The_test_name_is_normalised_and_short()
    {
        string output = "✖   retries   3 times  " + new string('x', 100) + " (12ms)\nError: boom";

        string line = RulingFailure.Line(output)!;

        Assert.StartsWith("Error: boom | test: retries # times xxxx", line, StringComparison.Ordinal);
        Assert.Equal(RulingFailure.MaxTestNameCharacters, line[(line.IndexOf(RulingFailure.TestSeparator, StringComparison.Ordinal) + RulingFailure.TestSeparator.Length)..].Length);
    }

    /// <summary>A failure with no failing test named in its text keeps the message alone as its key.</summary>
    [Fact]
    public void A_failure_without_a_test_name_has_no_test_name_in_its_key()
    {
        string? line = RulingFailure.Line("Exit code: 1\nError: expected 5 got 6");

        Assert.Equal("Error: expected # got #", line);
    }

    /// <summary>The position of the failing assertion is not part of the key.</summary>
    [Fact]
    public void The_position_of_the_assertion_is_not_in_the_key()
    {
        string? line = RulingFailure.Line("Error: boom\n    at run (node_modules/runner/index.js:9:1)\n    at test (test/a.test.ts:4:2)");

        Assert.Equal("Error: boom", line);
    }

    /// <summary>A frame in the code under test is not the failing assertion: the key stays the same when its line moves.</summary>
    [Fact]
    public void A_source_file_frame_does_not_enter_the_failure_key()
    {
        const string before = "TypeError: Cannot read properties of undefined (reading 'push')\n    at Cart.add (/w/src/cart.js:7:16)";
        const string after = "TypeError: Cannot read properties of undefined (reading 'push')\n    at Cart.add (/w/src/cart.js:8:16)";

        Assert.Equal("TypeError: Cannot read properties of undefined (reading 'push')", RulingFailure.Line(before));
        Assert.True(RulingFailure.StillApplies(RulingFailure.Line(before), after));
    }

    /// <summary>Whatever the machine and the path style of the frames, the key is the same.</summary>
    [Theory]
    [InlineData("Error: boom\n    at add (/w/src/cart.js:7:1)\n    at t (/home/w/proj/tests/cart.test.js:4:2)")]
    [InlineData("Error: boom\n    at add (F:\\proj\\src\\cart.js:7:1)\n    at t (F:\\proj\\tests\\cart.test.js:4:2)")]
    [InlineData("Error: boom\n    at t (file:///F:/proj/tests/cart.test.js:4:2)")]
    public void The_key_is_the_same_on_every_machine(string output)
    {
        Assert.Equal("Error: boom", RulingFailure.Line(output));
    }

    /// <summary>When either line lacks a test name the messages alone are compared.</summary>
    [Fact]
    public void A_stored_test_name_does_not_drop_a_ruling_when_the_new_line_has_none()
    {
        string? stored = RulingFailure.Line("✖ adds an item (3ms)\nError: boom");

        Assert.Equal("Error: boom | test: adds an item", stored);
        Assert.True(RulingFailure.StillApplies(stored, "Error: boom\n    at t (somewhere)"));
    }

    /// <summary>A line stored with the older position of the assertion compares on its message only.</summary>
    [Fact]
    public void A_stored_line_with_a_file_position_compares_on_the_message_only()
    {
        const string stored = "Error: timeout @ test/alerts.test.ts:56";

        Assert.True(RulingFailure.StillApplies(stored, NamedFailureOtherLine));
        Assert.False(RulingFailure.StillApplies(stored, "Exit code: 1\nTypeError: other"));
    }

    /// <summary>A line stored before the cap left room for a position still matches a long message.</summary>
    [Fact]
    public void A_stored_long_line_matches_the_same_long_message_now()
    {
        string message = "Error: " + new string('x', 300);
        string stored = RulingFailure.Line(message)![..RulingFailure.MaxCharacters];
        string output = message + "\n    at t (test/a.test.ts:4:2)";

        Assert.True(RulingFailure.StillApplies(stored[..RulingFailure.MaxCharacters], output));
    }

    /// <summary>A short first sentence followed by a long one is cut at a word, so the substance is kept.</summary>
    [Fact]
    public void A_short_first_sentence_followed_by_a_long_one_falls_back_to_a_word_cut()
    {
        string paragraph = "The test is right. " + string.Join(' ', Enumerable.Repeat("discount", 40)) + ".";

        string cut = RulingNote.ForWorker(paragraph, [], null);

        Assert.True(cut.Length > "The test is right.".Length);
        Assert.True(cut.Length <= RulingNote.MaxCharacters);
        Assert.Contains("discount", cut);
    }

    /// <summary>A method call such as res.json() is not a file name, so its sentence is kept.</summary>
    [Fact]
    public void A_method_call_is_not_a_file_name()
    {
        const string paragraph = "The handler must call res.json() with the created item. It now calls res.send().";

        Assert.Equal(paragraph, RulingNote.ForWorker(paragraph, [], null));
    }

    /// <summary>A failure line stored before test names were kept still matches the same message.</summary>
    [Fact]
    public void A_stored_line_without_a_test_name_still_matches_the_same_message()
    {
        string? stored = "AssertionError [ERR_ASSERTION]: Expected values to be strictly equal: # !== #";

        Assert.True(RulingFailure.StillApplies(stored, StatusFailureOtherNumbers));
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
