using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text;
using Microsoft.Agents.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging;
using static AgentFleet.Tests.TestDoubles;

namespace AgentFleet.Tests;

// Helpers used by more than one test class of this family.
public abstract partial class TestDisputeTestBase
{
    internal static readonly TestFileText NodeFrozen = new("tests/fail.test.mjs",
        "describe('math', () => {\n  test('adds', () => { expect(add(1, 2)).toBe(3); });\n" +
        "  test('subtracts', () => { expect(add(1, 2)).toBe(-1); });\n  test.skip('later', () => { expect(1).toBe(2); });\n});\n");

    // The same run with the TAP reporter: the failing test is an indented "not ok" line, and the suite's own "not ok" line
    // (type suite in its diagnostic block) names no test.
    internal const string NodeTapOutput =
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
}
