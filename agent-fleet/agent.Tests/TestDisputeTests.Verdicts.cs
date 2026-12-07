namespace AgentFleet.Tests;

public sealed partial class TestDisputeTestsVerdicts : TestDisputeTestBase
{
    [Fact]
    public void A_dispute_is_read_from_the_reply_calls()
    {
        var reply = new StepAgentReply("", 1, false, [new AgentToolCall("dispute_test", new Dictionary<string, string?>
        {
            ["tests"] = "Rejects_over_limit",
            ["reason"] = "expects 10 but the task says 11"
        })]);

        TestDisputeCall call = TestDispute.DisputeFrom(reply)!;

        Assert.Equal("Rejects_over_limit", call.Tests);
        Assert.Equal("expects 10 but the task says 11", call.Reason);
        Assert.Null(TestDispute.DisputeFrom(new StepAgentReply("", 0, false)));
    }

    [Fact]
    public void A_test_wrong_verdict_with_one_file_is_read_with_its_complete_content()
    {
        string reply = "VERDICT: TEST-WRONG\nFILE: tests/LimitTests.cs\n```csharp\npublic class LimitTests { }\n```\n";

        TestRulingVerdict verdict = TestRuling.Parse(reply);

        Assert.Equal(TestRulingKind.TestWrong, verdict.Kind);
        TestFileText file = Assert.Single(verdict.Files);
        Assert.Equal("tests/LimitTests.cs", file.Path);
        Assert.Equal("public class LimitTests { }\n", file.Text);
    }

    [Fact]
    public void A_test_wrong_verdict_reads_every_file_block()
    {
        string reply = "VERDICT: TEST-WRONG\nFILE: tests/A.cs\n```\na\n```\nFILE: tests/B.cs\n```\nb\n```";

        TestRulingVerdict verdict = TestRuling.Parse(reply);

        Assert.Equal(TestRulingKind.TestWrong, verdict.Kind);
        Assert.Equal(["tests/A.cs", "tests/B.cs"], verdict.Files.Select(file => file.Path));
    }

    [Fact]
    public void A_code_wrong_verdict_gives_the_paragraph()
    {
        TestRulingVerdict verdict = TestRuling.Parse("VERDICT: CODE-WRONG\n\nThe limit must reject the eleventh call.\n");

        Assert.Equal(TestRulingKind.CodeWrong, verdict.Kind);
        Assert.Equal("The limit must reject the eleventh call.", verdict.Paragraph);
    }

    [Theory]
    [InlineData("verdict: test-wrong\nFILE: tests/A.cs\n```\na\n```")]
    [InlineData("Verdict: Code-Wrong\nThe code must reject it.")]
    public void The_verdict_is_read_whatever_its_case(string reply)
    {
        Assert.NotEqual(TestRulingKind.NoVerdict, TestRuling.Parse(reply).Kind);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("I think the test is probably wrong.")]
    [InlineData("FILE: tests/A.cs\n```\na\n```")]
    [InlineData("The verdict: TEST-WRONG\nFILE: tests/A.cs\n```\na\n```")]
    [InlineData("VERDICT: TEST-WRONG\nFILE: tests/A.cs\n```\na\n")]
    [InlineData("VERDICT: TEST-WRONG\nFILE: tests/A.cs\nno fence here")]
    [InlineData("VERDICT: TEST-WRONG\nNo file is named here.")]
    [InlineData("VERDICT: CODE-WRONG\n")]
    [InlineData("VERDICT: TEST-WRONG\nFILE: tests/A.cs\n```\na\n```\nVERDICT: CODE-WRONG\nThe code is wrong.")]
    [InlineData("VERDICT: CODE-WRONG\nThe limit must refuse zero.\nVERDICT: TEST-WRONG\nFILE: tests/A.cs\n```\na\n```")]
    [InlineData("VERDICT: TEST-WRONG\nFILE: tests/A.cs\n```\na\n```\nVERDICT: TEST-WRONG\nFILE: tests/B.cs\n```\nb\n```")]
    [InlineData("**VERDICT: CODE-WRONG**\nThe code must refuse zero.\n**VERDICT: TEST-WRONG**\nFILE: tests/A.cs\n```\na\n```")]
    [InlineData("VERDICT: TEST-WRONG.\nFILE: tests/A.cs\n```\na\n```\nVERDICT: TEST-WRONG.\nFILE: tests/B.cs\n```\nb\n```")]
    // Measured: a ruler copied the prompt's own format line back as its "paragraph", and the worker was told nothing.
    [InlineData("VERDICT: CODE-WRONG\nOne paragraph that restates what the check reports and quotes the step's own sentence that decides it. Do not tell the worker how to change the code. If the check seems to conflict with the step's text, quote both and ask which one wins.")]
    [InlineData("**VERDICT: CODE-WRONG**\n\n> One paragraph that restates what the check reports and quotes the step's own sentence that decides it. Do not tell the worker how to change the code. If the check seems to conflict with the step's text, quote both and ask which one wins.\n")]
    [InlineData("VERDICT: CODE-WRONG\n- `one paragraph that restates what the check reports and quotes the step's own sentence that decides it do not tell the worker how to change the code if the check seems to conflict with the step's text quote both and ask which one wins`")]
    public void Anything_that_cannot_be_read_is_no_verdict(string? reply)
    {
        Assert.Equal(TestRulingKind.NoVerdict, TestRuling.Parse(reply).Kind);
    }

    [Theory]
    [InlineData("**VERDICT: CODE-WRONG**\nThe limit must refuse zero.")]
    [InlineData("**VERDICT:** CODE-WRONG\nThe limit must refuse zero.")]
    [InlineData("VERDICT: CODE-WRONG.\nThe limit must refuse zero.")]
    [InlineData("- `VERDICT: CODE-WRONG`\nThe limit must refuse zero.")]
    [InlineData("## VERDICT: CODE-WRONG\nThe limit must refuse zero.")]
    public void A_verdict_line_in_markdown_or_with_a_full_stop_is_still_the_verdict(string reply)
    {
        TestRulingVerdict verdict = TestRuling.Parse(reply);

        Assert.Equal(TestRulingKind.CodeWrong, verdict.Kind);
        Assert.Equal("The limit must refuse zero.", verdict.Paragraph);
    }

    [Fact]
    public void A_paragraph_that_uses_the_template_words_inside_a_real_sentence_is_still_a_verdict()
    {
        TestRulingVerdict verdict = TestRuling.Parse(
            "VERDICT: CODE-WRONG\nOne paragraph that restates what the check reports and quotes the step's own sentence that decides it: the step says \"refuse zero before it counts the call\".");

        Assert.Equal(TestRulingKind.CodeWrong, verdict.Kind);
    }

    [Fact]
    public void A_test_wrong_verdict_in_markdown_is_read_with_its_files()
    {
        TestRulingVerdict verdict = TestRuling.Parse("**VERDICT: TEST-WRONG**\nFILE: tests/A.cs\n```\na\n```\n");

        Assert.Equal(TestRulingKind.TestWrong, verdict.Kind);
        Assert.Equal("tests/A.cs", Assert.Single(verdict.Files).Path);
    }

    [Fact]
    public void The_same_code_wrong_verdict_said_twice_gives_the_paragraph_after_the_first_without_the_second_line()
    {
        TestRulingVerdict verdict = TestRuling.Parse("VERDICT: CODE-WRONG\nThe limit must refuse zero.\n**VERDICT: CODE-WRONG**\nAgain.");

        Assert.Equal(TestRulingKind.CodeWrong, verdict.Kind);
        Assert.Equal("The limit must refuse zero.\nAgain.", verdict.Paragraph);
    }

    [Fact]
    public void A_verdict_after_a_line_of_analysis_is_read()
    {
        TestRulingVerdict verdict = TestRuling.Parse("Let me analyze this.\nThe test closes nothing.\nVERDICT: CODE-WRONG\nClose the server.");

        Assert.Equal(TestRulingKind.CodeWrong, verdict.Kind);
        Assert.Equal("Close the server.", verdict.Paragraph);
    }

    [Fact]
    public void The_ruling_prompt_asks_for_the_verdict_line_first_and_allows_a_reason_after_it()
    {
        PlanRecord plan = NewPlan(Step("limit"));

        string prompt = TestRuling.BuildPrompt(new TestRulingParts(plan, plan.Steps[0], new TestRulingFiles([Limit("x")], []), new TestRulingEvidence("output", "reason")));

        Assert.Contains("Start your answer with the VERDICT line", prompt);
        Assert.Contains("restates what the check reports and quotes the step's own sentence that decides it", prompt);
        Assert.DoesNotContain("and nothing else", prompt);
    }

    [Fact]
    public void The_ruling_prompt_asks_for_the_check_and_the_steps_words_and_prescribes_no_change()
    {
        PlanRecord plan = NewPlan(Step("limit"));

        string prompt = TestRuling.BuildPrompt(new TestRulingParts(plan, plan.Steps[0], new TestRulingFiles([Limit("x")], []), new TestRulingEvidence("output", "reason")));

        Assert.Contains("Do not tell the worker how to change the code", prompt);
        Assert.Contains("quote both and ask which one wins", prompt);
        Assert.DoesNotContain("what the code must do to satisfy the test", prompt);
    }

    [Fact]
    public void The_request_for_a_missing_verdict_asks_for_the_check_and_the_steps_words_and_prescribes_no_change()
    {
        Assert.Contains("restates what the check reports and quotes the step's own sentence", TestRuling.VerdictRequest);
        Assert.Contains("without saying how to change the code", TestRuling.VerdictRequest);
        Assert.Contains("quote both and ask which one wins", TestRuling.VerdictRequest);
        Assert.DoesNotContain("what the code must do to satisfy the test", TestRuling.VerdictRequest);
    }

    [Fact]
    public void A_reply_that_only_mentions_the_verdict_in_a_sentence_is_no_verdict()
    {
        Assert.Equal(TestRulingKind.NoVerdict, TestRuling.Parse("My VERDICT: CODE-WRONG is that the code needs a close.").Kind);
    }

    [Fact]
    public void Two_file_blocks_for_the_same_path_are_no_verdict()
    {
        string reply = "VERDICT: TEST-WRONG\nFILE: tests/A.cs\n```\na\n```\nFILE: tests/A.cs\n```\nb\n```";

        Assert.Equal(TestRulingKind.NoVerdict, TestRuling.Parse(reply).Kind);
    }

    [Theory]
    [InlineData("`tests/LimitTests.cs`")]
    [InlineData("\"tests/LimitTests.cs\"")]
    [InlineData("'tests/LimitTests.cs'")]
    public void A_file_path_in_backticks_or_quotes_is_read_as_the_path(string pathText)
    {
        string reply = "VERDICT: TEST-WRONG\nFILE: " + pathText + "\n```csharp\npublic class LimitTests { }\n```";

        TestRulingVerdict verdict = TestRuling.Parse(reply);

        Assert.Equal(TestRulingKind.TestWrong, verdict.Kind);
        Assert.Equal("tests/LimitTests.cs", Assert.Single(verdict.Files).Path);
    }
}
