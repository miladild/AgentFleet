namespace AgentFleet.Tests;

public sealed partial class FailureLocationTests
{
    [Fact]
    public void Every_failing_test_is_shown_as_written_with_its_input_and_its_comment()
    {
        string[] file =
        [
            "const { test } = require('node:test');",
            "const assert = require('node:assert');",
            "",
            "test('adds a tax-free day', () => {",
            "  // January 1 is tax-free whatever the weekday.",
            "  const janFirst = new Date(Date.UTC(2026, 0, 1));",
            "  assert.equal(taxFree(janFirst), true);",
            "});",
            "",
            "test('a weekend is tax-free', () => {",
            "  // Saturdays are tax-free in this made-up rule.",
            "  const saturday = new Date(Date.UTC(2026, 2, 7));",
            "  assert.equal(taxFree(saturday), true);",
            "});",
            "",
            "test('a weekday is not', () => {",
            "  // Wednesdays are never tax-free.",
            "  const wednesday = new Date(Date.UTC(2026, 2, 4));",
            "  assert.equal(taxFree(wednesday), false);",
            "});",
        ];
        WriteProjectFile(Path.Combine("test", "tax.test.js"), file);
        string Failure(string name, string assertion) =>
            $"✖ {name} (1.1ms)\n  AssertionError [ERR_ASSERTION]: Expected values to be strictly equal:\n" +
            $"      at TestContext.<anonymous> (test\\tax.test.js:{LineOf(file, assertion)}:3)\n";
        string output = "Exit code: 1\n" + Failure("adds a tax-free day", "assert.equal(taxFree(janFirst)") +
                        Failure("a weekend is tax-free", "assert.equal(taxFree(saturday)") +
                        Failure("a weekday is not", "assert.equal(taxFree(wednesday)") + "ℹ fail 3\n";

        string? where = FailureLocation.Describe(output, _root);

        Assert.Equal(
            Heading + "\n" +
            "- test/tax.test.js lines 4-7 (the failing test as written):\n" +
            "  4: test('adds a tax-free day', () => {\n" +
            "  5:   // January 1 is tax-free whatever the weekday.\n" +
            "  6:   const janFirst = new Date(Date.UTC(2026, 0, 1));\n" +
            "  7:   assert.equal(taxFree(janFirst), true);\n" +
            "- test/tax.test.js lines 10-13 (the failing test as written):\n" +
            "  10: test('a weekend is tax-free', () => {\n" +
            "  11:   // Saturdays are tax-free in this made-up rule.\n" +
            "  12:   const saturday = new Date(Date.UTC(2026, 2, 7));\n" +
            "  13:   assert.equal(taxFree(saturday), true);\n" +
            "- test/tax.test.js lines 16-19 (the failing test as written):\n" +
            "  16: test('a weekday is not', () => {\n" +
            "  17:   // Wednesdays are never tax-free.\n" +
            "  18:   const wednesday = new Date(Date.UTC(2026, 2, 4));\n" +
            "  19:   assert.equal(taxFree(wednesday), false);\n" +
            "The inputs and comments in these tests are the rules the code has to meet.",
            where?.Replace("\r\n", "\n"));
    }

    [Fact]
    public void A_frame_in_ordinary_source_keeps_the_single_line_form()
    {
        string? where = FailureLocation.Describe("at validate (C:\\x\\project\\src\\semver.js:4:28)", _root);

        Assert.Equal(
            Heading + "\n- src/semver.js line 4: const ids = prerelease.split('.');",
            where?.Replace("\r\n", "\n"));
    }

    [Fact]
    public void Two_frames_in_one_test_are_shown_as_one_block()
    {
        WriteProjectFile(Path.Combine("test", "sum.test.js"),
            ["test('sums two lists', () => {", "  const left = [1, 2];", "  assert.equal(sum(left), 3);", "  assert.equal(sum(left), 4);", "});"]);
        string output = "AssertionError: wrong sum\n" +
                        "    at TestContext.<anonymous> (test\\sum.test.js:3:3)\n" +
                        "    at TestContext.<anonymous> (test\\sum.test.js:4:3)";

        string? where = FailureLocation.Describe(output, _root)?.Replace("\r\n", "\n");

        Assert.NotNull(where);
        Assert.Equal(1, Occurrences(where, "(the failing test as written)"));
        Assert.Contains("- test/sum.test.js lines 1-4 (the failing test as written):\n  1: test('sums two lists', () => {", where);
    }

    [Fact]
    public void A_python_test_function_and_a_dotnet_fact_are_shown_as_whole_blocks()
    {
        WriteProjectFile(Path.Combine("tests", "test_hours.py"),
            ["import hours", "", "def test_closed_on_holiday():", "    day = date(2026, 6, 19)", "    assert hours.session(day) == 'closed'"]);
        WriteProjectFile(Path.Combine("tests", "HoursTests.cs"),
            ["using Xunit;", "", "public class HoursTests", "{", "    [Fact]", "    public void Closed_on_a_holiday()", "    {",
             "        var when = new DateTime(2026, 6, 19);", "        Assert.Equal(\"closed\", Hours.Session(when));", "    }", "}"]);
        string output = "  File \"tests/test_hours.py\", line 5, in test_closed_on_holiday\n" +
                        "   at HoursTests.Closed_on_a_holiday() in C:\\build\\project\\tests\\HoursTests.cs:line 9";

        string? where = FailureLocation.Describe(output, _root)?.Replace("\r\n", "\n");

        Assert.Contains("- tests/test_hours.py lines 3-5 (the failing test as written):\n  3: def test_closed_on_holiday():\n  4:     day = date(2026, 6, 19)", where);
        Assert.Contains("- tests/HoursTests.cs lines 5-9 (the failing test as written):\n  5:     [Fact]", where);
        Assert.Contains("  9:         Assert.Equal(\"closed\", Hours.Session(when));", where);
    }
}
