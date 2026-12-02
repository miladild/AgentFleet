namespace AgentFleet.Tests;

public sealed partial class FailureLocationTests
{
    [Fact]
    public void The_summary_keeps_the_first_project_frame_under_each_failure_and_drops_dependency_and_runtime_frames()
    {
        string output = "Exit code: 1\n" +
                        "✖ alpha one (1ms)\n  AssertionError [ERR_ASSERTION]: first\n" +
                        "      at helper (node_modules\\dep\\index.js:10:5)\n" +
                        "      at TestContext.<anonymous> (test\\alpha.test.ts:3:9)\n" +
                        "      at more (test\\alpha.test.ts:7:1)\n" +
                        "      at Test.run (node:internal/test_runner/test:1306:25)\n" +
                        "✖ beta two (1ms)\n  AssertionError [ERR_ASSERTION]: second\n" +
                        "      at TestContext.<anonymous> (test\\beta.test.ts:5:9)\n" +
                        "      at Test.run (node:internal/test_runner/test:1306:25)\n" +
                        "ℹ fail 2\n" +
                        string.Concat(Enumerable.Range(0, 80).Select(line => $"progress line {line} with some padding so the output is long enough to shorten\n"));
        Assert.True(output.Length > 2500);

        string shown = PlanTools.ShortenCheckOutput(output);

        Assert.Contains("at TestContext.<anonymous> (test\\alpha.test.ts:3:9)", shown);
        Assert.DoesNotContain("alpha.test.ts:7:1", shown);
        Assert.Contains("at TestContext.<anonymous> (test\\beta.test.ts:5:9)", shown);
        Assert.DoesNotContain("node_modules", shown);
        Assert.DoesNotContain("node:internal", shown);
    }

    [Fact]
    public void A_node_test_declaration_line_is_not_taken_for_the_place_a_test_failed()
    {
        string[] file =
        [
            "const { test } = require('node:test');",
            "",
            "test('opens late', () => {",
            "  const at = new Date(Date.UTC(2026, 5, 19, 8));",
            "  assert.equal(opensAt(at), 9);",
            "});",
            "",
            "test('closes early', () => {",
            "  const at = new Date(Date.UTC(2026, 5, 19, 20));",
            "  assert.equal(closesAt(at), 17);",
            "});",
        ];
        WriteProjectFile(Path.Combine("test", "hours.test.js"), file);
        // node:test prints a "test at <file>:<line>:<column>" line before each failure: the declaration, not the failing line.
        string Failure(string name, string assertion) =>
            "test at test\\hours.test.js:1:993\n" +
            $"✖ {name} (1.2ms)\n  AssertionError [ERR_ASSERTION]: Expected values to be strictly equal:\n" +
            $"      at TestContext.<anonymous> (test\\hours.test.js:{LineOf(file, assertion)}:3)\n";
        string output = "Exit code: 1\n✖ failing tests:\n\n" +
                        Failure("opens late", "assert.equal(opensAt") + Failure("closes early", "assert.equal(closesAt");

        string? where = FailureLocation.Describe(output, _root)?.Replace("\r\n", "\n");

        Assert.NotNull(where);
        Assert.Equal(2, Occurrences(where, "(the failing test as written)"));
        Assert.Contains("- test/hours.test.js lines 3-5 (the failing test as written):", where);
        Assert.Contains("- test/hours.test.js lines 8-10 (the failing test as written):", where);
        Assert.DoesNotContain("line 1:", where);
    }

    [Fact]
    public void Two_files_with_a_test_starting_on_the_same_line_are_two_blocks()
    {
        string[] first = ["const { test } = require('node:test');", "", "test('first file', () => {", "  const left = 1;", "  assert.equal(left, 2);", "});"];
        string[] second = ["const { test } = require('node:test');", "", "test('second file', () => {", "  const right = 3;", "  assert.equal(right, 4);", "});"];
        WriteProjectFile(Path.Combine("test", "first.test.js"), first);
        WriteProjectFile(Path.Combine("test", "second.test.js"), second);
        string output = $"AssertionError: first\n    at TestContext.<anonymous> (test\\first.test.js:{LineOf(first, "assert.equal(left")}:3)\n" +
                        $"AssertionError: second\n    at TestContext.<anonymous> (test\\second.test.js:{LineOf(second, "assert.equal(right")}:3)";

        string? where = FailureLocation.Describe(output, _root)?.Replace("\r\n", "\n");

        Assert.NotNull(where);
        Assert.Equal(2, Occurrences(where, "(the failing test as written)"));
        Assert.Contains("- test/first.test.js lines 3-5 (the failing test as written):\n  3: test('first file', () => {\n  4:   const left = 1;\n  5:   assert.equal(left, 2);", where);
        Assert.Contains("- test/second.test.js lines 3-5 (the failing test as written):\n  3: test('second file', () => {\n  4:   const right = 3;\n  5:   assert.equal(right, 4);", where);
    }
}
