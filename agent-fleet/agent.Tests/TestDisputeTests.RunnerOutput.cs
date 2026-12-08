namespace AgentFleet.Tests;

public sealed partial class TestDisputeTestsRunnerOutput : TestDisputeTestBase
{
    // The summary lines of the real pytest run, with the message after " - " that a name-at-the-end rule would miss.
    private static readonly TestFileText PytestFrozen = new("tests/test_fail.py",
        "def test_adds():\n    assert add(1, 2) == 3\n\ndef test_subtracts():\n    assert add(1, 2) == -1\n\n" +
        "@pytest.mark.parametrize(\"a,b,r\", [(1,1,2),(2,2,5)])\ndef test_table(a, b, r):\n    assert add(a, b) == r\n");

    [Fact]
    public void A_pytest_summary_line_with_its_message_still_names_the_frozen_test()
    {
        const string pytestOutput =
            "FAILED test_fail.py::test_subtracts - assert 3 == -1\n" +
            "FAILED test_fail.py::test_table[2-2-5] - assert 4 == 5\n" +
            "=================== 2 failed, 2 passed, 1 skipped in 0.08s ===================\n";

        Assert.Equal(2, TestDispute.FailingItems(pytestOutput).Count);
        Assert.True(Due(output: pytestOutput, frozen: [PytestFrozen]).Suspect);
    }

    // A jest failure is headed "● suite › test" in the default reporter, which the shared reading does not read.
    private static readonly TestFileText JestFrozen = new("tests/missing.test.js", "test('mul', () => { expect(multiply(2, 3)).toBe(6); });\n");

    [Fact]
    public void A_jest_failure_heading_names_the_frozen_test()
    {
        const string jestOutput =
            "FAIL ./missing.test.js\n" +
            "  ● mul\n\n" +
            "    TypeError: multiply is not a function\n\n" +
            "Test Suites: 1 failed, 1 total\n" +
            "Tests:       1 failed, 1 total\n";

        Assert.Equal(["mul"], TestDispute.FailingItems(jestOutput));
        Assert.True(Due(output: jestOutput, frozen: [JestFrozen]).Suspect);
    }

    // The real jest run also prints a test.each row as "table 2 2", while the frozen name is the template "table %i %i".
    // That row is not matched to its template, so the test is not suspect: refusing is the safe side.
    [Fact]
    public void A_jest_test_each_row_is_not_matched_to_its_template_so_no_test_is_suspect()
    {
        const string jestOutput =
            "FAIL ./fail.test.js\n" +
            "  ● math › subtracts\n\n" +
            "  ● math › table 2 2\n\n" +
            "Tests:       2 failed, 1 skipped, 2 passed, 5 total\n";
        var frozen = new TestFileText("tests/fail.test.js",
            "describe('math', () => {\n  test('subtracts', () => { expect(add(1, 2)).toBe(-1); });\n" +
            "  test.each([[1,1,2],[2,2,5]])('table %i %i', (a, b, r) => { expect(add(a, b)).toBe(r); });\n});\n");

        Assert.Contains("math › subtracts", TestDispute.FailingItems(jestOutput));
        DisputeReading due = Due(output: jestOutput, frozen: [frozen]);

        Assert.False(due.Suspect);
        Assert.Equal("not-a-frozen-test", due.Reason);
    }

    // The real vitest run: the FAIL line names the test, and the tree line "× subtracts 6ms" reads as "subtracts <time>".
    private static readonly TestFileText VitestFrozen = new("tests/vfail.test.mjs",
        "describe('math', () => {\n  test('adds', () => { expect(add(1, 2)).toBe(3); });\n" +
        "  test('subtracts', () => { expect(add(1, 2)).toBe(-1); });\n  test.skip('later', () => { expect(1).toBe(2); });\n});\n");

    [Fact]
    public void A_vitest_failure_names_the_frozen_test_on_its_fail_line_and_its_tree_line()
    {
        const string vitestOutput =
            " ❯ vfail.test.mjs (3 tests | 1 failed | 1 skipped) 9ms\n" +
            "   ❯ math (3)\n" +
            "     × subtracts 6ms\n\n" +
            " FAIL  vfail.test.mjs > math > subtracts\n" +
            "AssertionError: expected 3 to be -1 // Object.is equality\n\n" +
            " Test Files  1 failed (1)\n" +
            "      Tests  1 failed | 1 passed | 1 skipped (3)\n";

        Assert.Contains("subtracts <time>", TestDispute.FailingItems(vitestOutput));
        Assert.True(Due(output: vitestOutput, frozen: [VitestFrozen]).Suspect);
    }

    [Fact]
    public void A_vitest_file_that_fails_to_load_names_no_frozen_test()
    {
        const string vitestOutput =
            " FAIL  vmissing.test.mjs [ vmissing.test.mjs ]\n" +
            "Error: Cannot find module './nothing.js' imported from /work/project/vmissing.test.mjs\n";

        DisputeReading due = Due(output: vitestOutput, frozen: [VitestFrozen]);

        Assert.False(due.Suspect);
        Assert.Equal("not-a-frozen-test", due.Reason);
    }

    [Fact]
    public void The_tap_reporter_nested_failing_test_is_matched_and_its_suite_line_is_not_an_item()
    {
        Assert.Equal(["subtracts"], TestDispute.FailingItems(NodeTapOutput));
        Assert.True(Due(output: NodeTapOutput, frozen: [NodeFrozen]).Suspect);
    }

    [Fact]
    public void A_tap_line_that_names_a_test_file_is_not_an_item()
    {
        const string tapOutput =
            "TAP version 13\n" +
            "not ok 1 - tests/a.test.mjs\n" +
            "  ---\n" +
            "  type: 'test'\n" +
            "  ...\n" +
            "1..1\n";

        Assert.Empty(TestDispute.FailingItems(tapOutput));
        Assert.Equal("no-failing-items", Due(output: tapOutput, frozen: [NodeFrozen]).Reason);
    }

    // The jest heading of a suite that fails to run is taken from the real jest sample. The "● Console" heading is not from a
    // real run here: it is pinned as the reading the code applies to that heading. Either heading names no frozen test, so
    // it blocks a suspect, which is the safe side.
    [Fact]
    public void Jest_headings_of_a_suite_that_fails_to_run_or_a_console_block_block_a_suspect()
    {
        const string jestOutput =
            "FAIL ./syntax.test.js\n" +
            "  ● Test suite failed to run\n\n" +
            "    Jest encountered an unexpected token\n\n" +
            "  ● Console\n\n" +
            "    console.log\n" +
            "      hello\n\n" +
            "Test Suites: 1 failed, 1 total\n";

        Assert.Equal(["Console", "Test suite failed to run"], TestDispute.FailingItems(jestOutput));
        DisputeReading due = Due(output: jestOutput, frozen: [NodeFrozen]);

        Assert.False(due.Suspect);
        Assert.Equal("not-a-frozen-test", due.Reason);
    }
}
