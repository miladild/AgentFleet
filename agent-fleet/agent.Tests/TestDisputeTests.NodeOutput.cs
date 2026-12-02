namespace AgentFleet.Tests;

public sealed partial class TestDisputeTests
{
    // The spec reporter's output for a suite with a passing, a failing and a skipped test, copied from a real run of node's test
    // runner. The failing-tests header and the suite's own failure line name no test, so only the failing test is an item.
    private const string NodeSpecOutput =
            "▶ math\n" +
            "  ✔ adds (0.7338ms)\n" +
            "  ✖ subtracts (0.843ms)\n" +
            "  ﹣ later (0.1145ms) # SKIP\n" +
            "✖ math (3.854ms)\n" +
            "ℹ tests 3\n" +
            "ℹ suites 1\n" +
            "ℹ pass 1\n" +
            "ℹ fail 1\n" +
            "ℹ cancelled 0\n" +
            "ℹ skipped 1\n" +
            "ℹ todo 0\n" +
            "ℹ duration_ms 121.3053\n" +
            "\n" +
            "✖ failing tests:\n" +
            "\n" +
            "test at fail.test.mjs:6:3\n" +
            "✖ subtracts (0.843ms)\n" +
            "  AssertionError [ERR_ASSERTION]: Expected values to be strictly equal:\n" +
            "  \n" +
            "  3 !== -1\n" +
            "  \n" +
            "      at TestContext.<anonymous> (file:///work/project/fail.test.mjs:6:36)\n" +
            "      at Test.runInAsyncScope (node:async_hooks:227:14)\n" +
            "      at Test.run (node:internal/test_runner/test:1382:25)\n" +
            "      at Suite.processPendingSubtests (node:internal/test_runner/test:960:18)\n" +
            "      at Test.postRun (node:internal/test_runner/test:1522:19)\n" +
            "      at Test.run (node:internal/test_runner/test:1447:12)\n" +
            "      at async Promise.all (index 0)\n" +
            "      at async Suite.run (node:internal/test_runner/test:1869:7)\n" +
            "      at async startSubtestAfterBootstrap (node:internal/test_runner/harness:387:3) {\n" +
            "    generatedMessage: true,\n" +
            "    code: 'ERR_ASSERTION',\n" +
            "    actual: 3,\n" +
            "    expected: -1,\n" +
            "    operator: 'strictEqual',\n" +
            "    diff: 'simple'\n" +
            "  }\n" +
            "";

    // The same run with the TAP reporter: the failing test is an indented "not ok" line, and the suite's own "not ok" line
    // (type suite in its diagnostic block) names no test.
    private const string NodeTapOutput =
            "TAP version 13\n" +
            "# Subtest: math\n" +
            "    # Subtest: adds\n" +
            "    ok 1 - adds\n" +
            "      ---\n" +
            "      duration_ms: 0.6586\n" +
            "      type: 'test'\n" +
            "      ...\n" +
            "    # Subtest: subtracts\n" +
            "    not ok 2 - subtracts\n" +
            "      ---\n" +
            "      duration_ms: 0.8398\n" +
            "      type: 'test'\n" +
            "      location: '/work/project/fail.test.mjs:6:3'\n" +
            "      failureType: 'testCodeFailure'\n" +
            "      error: |-\n" +
            "        Expected values to be strictly equal:\n" +
            "        \n" +
            "        3 !== -1\n" +
            "        \n" +
            "      code: 'ERR_ASSERTION'\n" +
            "      name: 'AssertionError'\n" +
            "      expected: -1\n" +
            "      actual: 3\n" +
            "      operator: 'strictEqual'\n" +
            "      stack: |-\n" +
            "        TestContext.<anonymous> (file:///work/project/fail.test.mjs:6:36)\n" +
            "        Test.runInAsyncScope (node:async_hooks:227:14)\n" +
            "        Test.run (node:internal/test_runner/test:1382:25)\n" +
            "        Suite.processPendingSubtests (node:internal/test_runner/test:960:18)\n" +
            "        Test.postRun (node:internal/test_runner/test:1522:19)\n" +
            "        Test.run (node:internal/test_runner/test:1447:12)\n" +
            "        async Promise.all (index 0)\n" +
            "        async Suite.run (node:internal/test_runner/test:1869:7)\n" +
            "        async startSubtestAfterBootstrap (node:internal/test_runner/harness:387:3)\n" +
            "      ...\n" +
            "    # Subtest: later\n" +
            "    ok 3 - later # SKIP\n" +
            "      ---\n" +
            "      duration_ms: 0.1121\n" +
            "      type: 'test'\n" +
            "      ...\n" +
            "    1..3\n" +
            "not ok 1 - math\n" +
            "  ---\n" +
            "  duration_ms: 3.323\n" +
            "  type: 'suite'\n" +
            "  location: '/work/project/fail.test.mjs:4:1'\n" +
            "  failureType: 'subtestsFailed'\n" +
            "  error: '1 subtest failed'\n" +
            "  code: 'ERR_TEST_FAILURE'\n" +
            "  ...\n" +
            "1..1\n" +
            "# tests 3\n" +
            "# suites 1\n" +
            "# pass 1\n" +
            "# fail 1\n" +
            "# cancelled 0\n" +
            "# skipped 1\n" +
            "# todo 0\n" +
            "# duration_ms 234.8584\n" +
            "";

    private static readonly TestFileText NodeFrozen = new("tests/fail.test.mjs",
        "describe('math', () => {\n  test('adds', () => { expect(add(1, 2)).toBe(3); });\n" +
        "  test('subtracts', () => { expect(add(1, 2)).toBe(-1); });\n  test.skip('later', () => { expect(1).toBe(2); });\n});\n");

    [Fact]
    public void The_spec_reporter_failing_test_is_the_only_item_and_its_summary_lines_do_not_block_a_ruling()
    {
        Assert.Equal(["subtracts"], TestDispute.FailingItems(NodeSpecOutput));
        // The shared reading still takes the header as an item; the dispute path leaves it out.
        Assert.Contains("failing tests:", PlanFailure.FailingItems(NodeSpecOutput));
        Assert.True(Due(output: NodeSpecOutput, frozen: [NodeFrozen]).Due);
    }

    // From a real run on Windows. The failing test's name holds a URL path, which the shared reading of a failing line replaces with
    // "<path>", so the name in the test file never matched it and no ruling was ever asked for the step's own test.
    private const string NodeSpecOutputWithTeardownAssertion =
        "Exit code: 1\n" +
        "--- stdout ---\n" +
        "✔ GET /api/health reports activeAlerts=0 and lastFiredUtc=null with empty store (75.4405ms)\n" +
        "✔ GET /api/health reports activeAlerts=1 after adding an alert (48.6933ms)\n" +
        "✖ GET /api/health reports lastFiredUtc from history (13.87ms)\n" +
        "Assertion failed: !(handle->flags & UV_HANDLE_CLOSING), file src\\win\\async.c, line 94\n" +
        "ℹ tests 3\n" +
        "ℹ suites 0\n" +
        "ℹ pass 2\n" +
        "ℹ fail 1\n" +
        "ℹ cancelled 0\n" +
        "ℹ skipped 0\n" +
        "ℹ todo 0\n" +
        "ℹ duration_ms 940.0529\n" +
        "\n" +
        "✖ failing tests:\n" +
        "\n" +
        "test at test\\health-alerts.test.ts:1:2442\n" +
        "✖ GET /api/health reports lastFiredUtc from history (13.87ms)\n" +
        "  AssertionError [ERR_ASSERTION]: Expected values to be strictly equal:\n" +
        "  + actual - expected\n" +
        "  \n" +
        "  + undefined\n" +
        "  - '2026-01-02T00:00:00.000Z'\n";

    private static readonly TestFileText OwnHealthTests = new("test/health-alerts.test.ts",
        "test('GET /api/health reports lastFiredUtc from history', async () => { assert.equal(1, 1); });\n");

    [Fact]
    public void A_failing_test_whose_name_holds_a_url_path_still_matches_the_test_in_the_file()
    {
        Assert.Single(TestDispute.FailingItems(NodeSpecOutputWithTeardownAssertion));
        Assert.True(TestDispute.Matches("GET <path> reports lastFiredUtc from history", "GET /api/health reports lastFiredUtc from history"));
        Assert.True(TestRulingCoordinator.OnlyOwnTestsFail(NodeSpecOutputWithTeardownAssertion, [OwnHealthTests]));
    }

    [Fact]
    public void A_name_that_differs_beyond_its_path_still_does_not_match()
    {
        Assert.False(TestDispute.Matches("GET <path> reports lastFiredUtc from history", "GET /api/health reports activeAlerts"));
    }
}
