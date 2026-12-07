namespace AgentFleet.Tests;

public sealed partial class TestDisputeTestsPrompts : TestDisputeTestBase
{
    [Fact]
    public void The_prompt_says_what_the_ruler_may_do_and_how_to_answer()
    {
        PlanRecord plan = NewPlan(Step("limit"));
        plan = plan with { Goal = "Limit calls to ten a minute", Requirements = [new PlanRequirement("R1", "The eleventh call in a minute is refused", [])] };
        string output = "FAILED LimitTests.Rejects_over_limit\n" + plan.WorkingDirectory + "\\tests\\LimitTests.cs(4,10): error";

        string prompt = TestRuling.BuildPrompt(new TestRulingParts(plan, plan.Steps[0], new TestRulingFiles(FrozenFiles, []), new TestRulingEvidence(output, "expects 10 but the task says 11")));

        Assert.Contains("did not write", prompt);
        Assert.Contains("VERDICT: TEST-WRONG", prompt);
        Assert.Contains("VERDICT: CODE-WRONG", prompt);
        Assert.Contains("FILE: <project-relative path>", prompt);
        Assert.Contains("Limit calls to ten a minute", prompt);
        Assert.Contains("The eleventh call in a minute is refused", prompt);
        Assert.Contains("expects 10 but the task says 11", prompt);
        Assert.Contains("tests\\LimitTests.cs(4,10)", prompt);
        Assert.DoesNotContain("C:\\work\\tests", prompt);
    }

    [Fact]
    public void The_changed_files_in_the_prompt_stay_within_their_cap()
    {
        PlanRecord plan = NewPlan(Step("limit"));
        // A marker character that no other part of the prompt uses, so the count is the changed files' text alone.
        TestFileText[] changed = [new("src/a.cs", new string('~', 15000)), new("src/b.cs", new string('~', 15000)), new("src/c.cs", new string('~', 15000))];

        string prompt = TestRuling.BuildPrompt(new TestRulingParts(plan, plan.Steps[0], new TestRulingFiles(FrozenFiles, changed), new TestRulingEvidence(RejectsFailure, "reason")));

        int shown = prompt.Count(character => character == '~');
        Assert.True(shown <= 20000, $"the changed files take {shown} characters");
        Assert.True(shown >= 19000, $"the changed files take only {shown} characters, so the cap was not used");
        Assert.Contains("[the rest is cut]", prompt);
    }

    [Fact]
    public void A_prompt_with_a_budget_drops_the_changed_files_first_and_keeps_the_tests_whole()
    {
        PlanRecord plan = NewPlan(Step("limit"));
        TestFileText[] tests = [new("tests/A.cs", "// " + new string('t', 6000)), new("tests/B.cs", "// " + new string('t', 6000))];
        TestFileText[] changed = [new("src/a.cs", new string('~', 15000)), new("src/b.cs", new string('~', 15000))];

        string prompt = TestRuling.BuildPrompt(new TestRulingParts(plan, plan.Steps[0], new TestRulingFiles(tests, changed), new TestRulingEvidence(RejectsFailure, "reason")), maxCharacters: 20000);

        Assert.True(prompt.Length <= 20000, $"the prompt has {prompt.Length} characters");
        Assert.Contains(new string('t', 6000), prompt);
        int shown = prompt.Count(character => character == '~');
        Assert.True(shown > 0, "the changed files are cut, not removed, while there is room");
        Assert.True(shown < 30000 - 5000, $"the changed files still take {shown} characters");
    }

    [Fact]
    public void A_prompt_with_a_budget_cuts_test_files_and_output_when_the_changed_files_are_not_enough()
    {
        PlanRecord plan = NewPlan(Step("limit"));
        TestFileText[] tests = [new("tests/A.cs", "// " + new string('t', 12000)), new("tests/B.cs", "// " + new string('t', 12000))];
        string output = new string('o', 4000);
        TestFileText[] changed = [new("src/a.cs", new string('~', 15000))];

        string prompt = TestRuling.BuildPrompt(new TestRulingParts(plan, plan.Steps[0], new TestRulingFiles(tests, changed), new TestRulingEvidence(output, "reason")), maxCharacters: 12000);

        Assert.True(prompt.Length <= 12000, $"the prompt has {prompt.Length} characters");
        Assert.DoesNotContain("~", prompt);
        Assert.Contains(new string('t', 2500), prompt);
        Assert.DoesNotContain(new string('t', 5000), prompt);
        Assert.Contains("VERDICT: TEST-WRONG", prompt);
    }

    [Fact]
    public void A_prompt_that_fits_its_budget_is_the_same_as_one_without_a_budget()
    {
        PlanRecord plan = NewPlan(Step("limit"));

        string without = TestRuling.BuildPrompt(new TestRulingParts(plan, plan.Steps[0], new TestRulingFiles(FrozenFiles, []), new TestRulingEvidence(RejectsFailure, "reason")));
        string within = TestRuling.BuildPrompt(new TestRulingParts(plan, plan.Steps[0], new TestRulingFiles(FrozenFiles, []), new TestRulingEvidence(RejectsFailure, "reason")), maxCharacters: 100000);

        Assert.Equal(without, within);
    }

    [Fact]
    public void The_prompt_cuts_long_test_files_and_output()
    {
        PlanRecord plan = NewPlan(Step("limit"));
        string longTest = "// " + new string('t', 20000);
        string longOutput = new string('o', 9000);

        string prompt = TestRuling.BuildPrompt(new TestRulingParts(plan, plan.Steps[0], new TestRulingFiles([new TestFileText("tests/LimitTests.cs", longTest)], []), new TestRulingEvidence(longOutput, "reason")));

        Assert.DoesNotContain(new string('t', 12001), prompt);
        Assert.Contains(new string('t', 11000), prompt);
        Assert.DoesNotContain(new string('o', 4001), prompt);
    }

    [Fact]
    public void A_test_file_with_a_line_of_three_backticks_keeps_its_fence_in_the_prompt()
    {
        PlanRecord plan = NewPlan(Step("limit"));
        const string content = "public class LimitTests\n{\n```\n    [Fact]\n    public void Rejects_over_limit() { }\n}\n";

        string prompt = TestRuling.BuildPrompt(new TestRulingParts(plan, plan.Steps[0], new TestRulingFiles([new TestFileText("tests/LimitTests.cs", content)], []), new TestRulingEvidence(RejectsFailure, "reason")));

        Assert.Contains("FILE: tests/LimitTests.cs" + Environment.NewLine + "````" + Environment.NewLine + content.TrimEnd() + Environment.NewLine + "````", prompt);
    }
}
