namespace AgentFleet.Tests;

// node's own test runner under tsx (node --import tsx --test test/alerts.test.ts). tsx moves every test declaration to line 1 or 2,
// and an assertion may quote an error the code under test threw ("SyntaxError: Unexpected token" from JSON.parse). Such a run
// executed its tests and some failed: it is not a build error. A test file that tsx could not transform, or that imports a module
// that is missing, never ran a test: that is one. The outputs are the runner's own, with the folder renamed.
public sealed class NodeTsxCheckOutputTests
{
    // The first round of a tests step: eleven tests ran, two failed, one of them on a JSON parse error's message.
    internal const string TwoAssertionsFail = """
        Exit code: 1
        --- stdout ---
        ✖ add validates symbol (8.6595ms)
        ✔ add validates direction (0.7381ms)
        ✔ add validates price (0.5315ms)
        ✔ add uppercases and trims symbol (1.8395ms)
        ✔ remove returns true once and false the second time (3.0579ms)
        ✔ an above alert fires at exactly its level and is gone from list() (3.2032ms)
        ✔ a below alert does not fire while the price is above its level (1.92ms)
        ✔ an alert fires only once (2.9459ms)
        ✔ history is newest first and respects the limit (24.4439ms)
        ✔ a second AlertStore over the same file sees active alerts and history (5.2922ms)
        ✖ a corrupt file throws an Error that contains its path (4.3212ms)
        ℹ tests 11
        ℹ suites 0
        ℹ pass 9
        ℹ fail 2
        ℹ cancelled 0
        ℹ skipped 0
        ℹ todo 0
        ℹ duration_ms 490.7717

        ✖ failing tests:

        test at test\alerts.test.ts:1:478
        ✖ add validates symbol (8.6595ms)
          AssertionError [ERR_ASSERTION]: Missing expected exception.
              at TestContext.<anonymous> (C:\work\project\test\alerts.test.ts:19:12)
              at Test.runInAsyncScope (node:async_hooks:227:14)
              at Test.run (node:internal/test_runner/test:1306:25)
              at Test.start (node:internal/test_runner/test:1262:17)
              at startSubtestAfterBootstrap (node:internal/test_runner/harness:387:17) {
            generatedMessage: false,
            code: 'ERR_ASSERTION',
            actual: undefined,
            expected: undefined,
            operator: 'throws',
            diff: 'simple'
          }

        test at test\alerts.test.ts:1:3627
        ✖ a corrupt file throws an Error that contains its path (4.3212ms)
          AssertionError [ERR_ASSERTION]: The input did not match the regular expression /alerts/. Input:

          `SyntaxError: Unexpected token 'o', "not valid json" is not valid JSON`

              at Object.<anonymous> (C:\work\project\test\alerts.test.ts:140:62)
              at expectedException (node:assert:547:17)
              at expectsError (node:assert:672:21)
              at strict.throws (node:assert:728:3)
              at TestContext.<anonymous> (C:\work\project\test\alerts.test.ts:140:10)
              at Test.runInAsyncScope (node:async_hooks:226:14)
              at Test.run (node:internal/test_runner/test:1402:25)
              at Test.processPendingSubtests (node:internal/test_runner/test:974:18)
              at Test.postRun (node:internal/test_runner/test:1542:19)
              at Test.run (node:internal/test_runner/test:1467:12) {
            generatedMessage: true,
            code: 'ERR_ASSERTION',
            actual: `SyntaxError: Unexpected token 'o', "not valid json" is not valid JSON`,
            expected: /alerts/,
            operator: 'match',
            diff: 'simple'
          }
        """;

    // The second round: the same file, now with only the JSON parse error's assertion failing.
    internal const string OneAssertionFails = """
        Exit code: 1
        --- stdout ---
        ✔ add validates symbol (2.2464ms)
        ✔ add validates direction (0.6142ms)
        ✔ add validates price (0.4524ms)
        ✔ add uppercases and trims symbol (3.3431ms)
        ✔ remove returns true once and false the second time (3.0849ms)
        ✔ an above alert fires at exactly its level and is gone from list() (4.8704ms)
        ✔ a below alert does not fire while the price is above its level (4.4478ms)
        ✔ an alert fires only once (5.8135ms)
        ✔ history is newest first and respects the limit (24.3525ms)
        ✔ a second AlertStore over the same file sees active alerts and history (3.2646ms)
        ✖ a corrupt file throws an Error that contains its path (4.3149ms)
        ℹ tests 11
        ℹ suites 0
        ℹ pass 10
        ℹ fail 1
        ℹ cancelled 0
        ℹ skipped 0
        ℹ todo 0
        ℹ duration_ms 449.0974

        ✖ failing tests:

        test at test\alerts.test.ts:1:3627
        ✖ a corrupt file throws an Error that contains its path (4.3149ms)
          AssertionError [ERR_ASSERTION]: The input did not match the regular expression /alerts/. Input:

          `SyntaxError: Unexpected token 'o', "not valid json" is not valid JSON`

              at Object.<anonymous> (C:\work\project\test\alerts.test.ts:140:62)
              at expectedException (node:assert:547:17)
              at TestContext.<anonymous> (C:\work\project\test\alerts.test.ts:140:10) {
            generatedMessage: true,
            code: 'ERR_ASSERTION',
            actual: `SyntaxError: Unexpected token 'o', "not valid json" is not valid JSON`,
            expected: /alerts/,
            operator: 'match',
            diff: 'simple'
          }
        """;

    // A test file that imports a module that does not exist: the file never loads and node counts it as the one failing test.
    internal const string MissingImport = """
        Exit code: 1
        --- stdout ---
        ✖ test\missing.test.ts (507.5231ms)
        ℹ tests 1
        ℹ suites 0
        ℹ pass 0
        ℹ fail 1
        ℹ cancelled 0
        ℹ skipped 0
        ℹ todo 0
        ℹ duration_ms 516.2595

        ✖ failing tests:

        test at test\missing.test.ts:1:1
        ✖ test\missing.test.ts (507.5231ms)
          'test failed'
        --- stderr ---
        node:internal/modules/cjs/loader:1603
          const err = new Error(message);
                      ^

        Error: Cannot find module '../src/missing'
        Require stack:
        - C:\work\project\test\missing.test.ts
            at node:internal/modules/cjs/loader:1603:15
            at defaultResolve (node:internal/modules/cjs/loader:1226:20) {
          code: 'MODULE_NOT_FOUND',
          requireStack: [
            'C:\\work\\project\\test\\missing.test.ts'
          ]
        }

        Node.js v26.13.0
        """;

    // A TypeScript syntax error in the test file: esbuild cannot transform it, so no test runs.
    internal const string TypeScriptSyntaxError = """
        Exit code: 1
        --- stdout ---
        ✖ test\syntax.test.ts (345.0248ms)
        ℹ tests 1
        ℹ suites 0
        ℹ pass 0
        ℹ fail 1
        ℹ cancelled 0
        ℹ skipped 0
        ℹ todo 0
        ℹ duration_ms 358.0207

        ✖ failing tests:

        test at test\syntax.test.ts:1:1
        ✖ test\syntax.test.ts (345.0248ms)
          'test failed'
        --- stderr ---
        node:internal/modules/run_main:111
            triggerUncaughtException(
            ^

        Error: Transform failed with 1 error:
        C:\work\project\test\syntax.test.ts:2:36: ERROR: Unexpected ";"
            at failureErrorWithLog (C:\work\project\node_modules\esbuild\lib\main.js:1752:15)
            at Socket.readFromStdout (C:\work\project\node_modules\esbuild\lib\main.js:864:7) {
          name: 'TransformError'
        }

        Node.js v26.13.0
        """;

    // Two test files, one of which tsx could not transform: the other's tests ran, but the broken file is still a build error.
    internal const string OneFileOfTwoDoesNotTransform = """
        Exit code: 1
        --- stdout ---
        ✔ add uppercases (0.225ms)
        ✖ test\syntax.test.ts (345.0248ms)
        ℹ tests 2
        ℹ suites 0
        ℹ pass 1
        ℹ fail 1
        --- stderr ---
        Error: Transform failed with 1 error:
        C:\work\project\test\syntax.test.ts:2:36: ERROR: Unexpected ";"
          name: 'TransformError'
        """;

    // Each run with how many tests it executed and how many of them failed.
    public static TheoryData<string, int, int> RunsWhoseAssertionsFail => new()
    {
        { TwoAssertionsFail, 11, 2 },
        { OneAssertionFails, 11, 1 }
    };

    [Theory]
    [MemberData(nameof(RunsWhoseAssertionsFail))]
    public void Failed_assertions_that_quote_a_syntax_error_are_failing_tests_and_not_a_build_error(string output, int executed, int failing)
    {
        Assert.False(PlanFailure.BuildBroken(output));

        TestFirstDecision decision = TestFirst.Evaluate(output, ["test/alerts.test.ts"]);
        Assert.Equal("accepted", decision.Outcome);
        Assert.Equal(executed, decision.Executed);
        Assert.Equal(failing, decision.Failing);
    }

    [Theory]
    [MemberData(nameof(RunsWhoseAssertionsFail))]
    public void Failed_assertions_that_quote_a_syntax_error_read_as_test_failures_everywhere(string output, int executed, int failing)
    {
        _ = executed;
        Assert.Equal(OutcomeClass.TestFailure, OutcomeClassifier.Of(1, false, output));
        Assert.NotEqual(FailureClass.CheckDefect, PlanFailure.Classify(null, output, []));
        Assert.Equal(new RoundScore(true, failing), RoundScore.Of(PlanFailure.FailureSignature(output), output));
    }

    public static TheoryData<string> RunsThatDidNotLoadATestFile => new()
    {
        MissingImport,
        TypeScriptSyntaxError,
        OneFileOfTwoDoesNotTransform
    };

    [Theory]
    [MemberData(nameof(RunsThatDidNotLoadATestFile))]
    public void A_test_file_that_did_not_load_under_tsx_is_still_a_build_error(string output)
    {
        Assert.True(PlanFailure.BuildBroken(output));
        Assert.Equal("build-error", TestFirst.Evaluate(output, ["test/alerts.test.ts"]).Outcome);
        Assert.Equal(OutcomeClass.CompileError, OutcomeClassifier.Of(1, false, output));
    }

    [Fact]
    public void A_syntax_error_printed_outside_any_test_still_breaks_the_build_beside_a_failed_assertion()
    {
        // The assertion's details are skipped, but a parser error at the left margin after them is the runner's own.
        const string output = "Exit code: 1\n✖ reads the file (4ms)\n  AssertionError: expected 1 to equal 2\nℹ tests 1\nℹ fail 1\nSyntaxError: Unexpected token '}'\n";

        Assert.True(PlanFailure.BuildBroken(output));
    }

    [Fact]
    public void A_tap_failure_whose_yaml_quotes_a_syntax_error_is_a_failing_test()
    {
        const string output = "Exit code: 1\nnot ok 1 - rejects corrupt files\n  ---\n  error: 'SyntaxError: Unexpected token o in JSON'\n  ...\n# tests 1\n# fail 1\n";

        Assert.False(PlanFailure.BuildBroken(output));
        Assert.Equal("accepted", TestFirst.Evaluate(output, ["test/alerts.test.js"]).Outcome);
    }

    [Fact]
    public void A_jest_failure_that_quotes_a_syntax_error_is_a_failing_test_and_a_suite_that_did_not_run_is_not()
    {
        const string failed = "Exit code: 1\n  ● alerts › rejects corrupt files\n\n    expect(received).toMatch(expected)\n\n    Received: \"SyntaxError: Unexpected token o in JSON\"\n\nTests:       1 failed, 2 passed, 3 total\n";
        const string notRun = "Exit code: 1\n  ● Test suite failed to run\n\n    SyntaxError: Unexpected token (3:5)\n\nTests:       0 total\n";

        Assert.False(PlanFailure.BuildBroken(failed));
        Assert.True(PlanFailure.BuildBroken(notRun));
    }
}
