using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Configuration;

namespace AgentFleet.Tests;

public sealed class TestFirstTests
{
    private const string Failed = "Exit code: 1\n  Failed Limits.rejects_zero [1 ms]\nFailed! - Failed: 1, Passed: 0, Skipped: 0, Total: 1";
    private const string Passed = "Exit code: 0\nPassed! - Failed: 0, Passed: 1, Skipped: 0, Total: 1";

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("off", false)]
    [InlineData(" ON ", true)]
    public void Mode_is_explicit_and_defaults_off(string? value, bool expected) =>
        Assert.Equal(expected, TestFirst.ParseMode(value, null) == TestFirstMode.On);

    [Fact]
    public void Unknown_mode_warns_once_and_is_off()
    {
        var logger = new RecordingLogger();
        Assert.Equal(TestFirstMode.Off, TestFirst.ParseMode("invalid", logger));
        Assert.Single(logger.Warnings);
    }

    [Theory]
    [InlineData(Failed, "accepted")]
    [InlineData(Passed, "tests-pass")]
    [InlineData("Exit code: 1\nNo test is available in project", "no-test-ran")]
    [InlineData("Exit code: 1\nerror CS1002: ; expected\nBuild FAILED", "build-error")]
    [InlineData("Exit code: 1\nsomething failed", "unreadable")]
    [InlineData("Exit code: 1\nFAILED cannot_import\nModuleNotFoundError: missing", "no-test-ran")]
    [InlineData("Exit code: 1\nnot ok 1 - tests/limits.test.js\n# tests 1\n# fail 1\nSyntaxError: Unexpected token", "build-error")]
    [InlineData("Exit code: 1\nnot ok 1 - rejects zero\n# tests 1\n# fail 1\n# skipped 0", "accepted")]
    [InlineData("Exit code: 1\n✖ rejects zero (2ms)\nℹ tests 1\nℹ fail 1\nℹ skipped 0", "accepted")]
    [InlineData("Exit code: 1\nnot ok 1 - tests/limits.test.mjs\n# tests 1\n# fail 1", "unreadable")]
    [InlineData("Exit code: 1\nnot ok 1 - tests/limits.test.js\n# tests 1\n# fail 1", "unreadable")]
    [InlineData("Exit code: 1\nnot ok 1 - tests/limits.test.cjs\n# tests 1\n# fail 1", "unreadable")]
    [InlineData("Exit code: 1\nnot ok 1 - tests/limits.test.ts\n# tests 1\n# fail 1", "unreadable")]
    [InlineData("Exit code: 1\nnot ok 1 - tests/limits.test.ts:12\n# tests 1\n# fail 1", "unreadable")]
    [InlineData("Exit code: 1\nnot ok 1 - limits.test.mjs\n# tests 1\n# fail 1", "unreadable")]
    [InlineData("Exit code: 1\nFailed Limits.rejects_zero\nFailed! - Failed: 0, Passed: 0, Skipped: 1, Total: 1", "no-test-ran")]
    [InlineData("Exit code: 1\nFailed Limits.rejects_zero\nFailed! - Failed: 1, Passed: 0, Skipped: 3, Total: 1", "no-test-ran")]
    [InlineData("Exit code: 1\n  Failed Limits.rejects_zero [1 ms]\n  Assert.Equal() Failure\n  Expected: No tests found\nFailed! - Failed: 1, Passed: 0, Skipped: 0, Total: 1", "accepted")]
    [InlineData("Exit code: 1\n  Failed Limits.rejects_zero [1 ms]\n  Expected: Cannot find module 'limits'\nFailed! - Failed: 1, Passed: 0, Skipped: 0, Total: 1", "accepted")]
    [InlineData("Exit code: 1\nnot ok 1 - suite\n    not ok 1 - rejects zero\n    # tests 1\n# tests 1\n# fail 1", "accepted")]
    [InlineData("Exit code: 1\nnot ok 1 - tests/limits.test.mjs\n    not ok 1 - rejects zero\n# tests 1\n# fail 1", "accepted")]
    [InlineData("Exit code: 1\nnot ok 1 - rejects zero\n  error: 'TypeError: limit is not a function'\n# tests 1\n# fail 1", "accepted")]
    [InlineData("Exit code: 1\nnot ok 1 - rejects zero\r\n# tests 1\r\n# fail 1", "accepted")]
    [InlineData("Exit code: 1\nFailed! - Failed: 0, Passed: 3, Skipped: 0, Total: 3\nerror TS2322: Type 'string' is not assignable\nBuild FAILED", "build-error")]
    [InlineData("Exit code: 1\nFailed! - Failed: 0, Passed: 3, Skipped: 0, Total: 3\nerror: lint failed", "unreadable")]
    [InlineData("Failed Limits.rejects_zero\nFailed! - Failed: 1, Passed: 0, Skipped: 0, Total: 1", "unreadable")]
    [InlineData("Exit code: 1\n  Failed Limits.rejects_zero [1 ms]\n  Failed! - Failed: 0, Passed: 0, Skipped: 3, Total: 3\nFailed! - Failed: 1, Passed: 0, Skipped: 0, Total: 2", "accepted")]
    public void Decision_requires_an_executed_failing_test(string output, string outcome)
    {
        TestFirstDecision decision = TestFirst.Evaluate(output, ["tests/LimitsTests.cs"]);
        Assert.Equal(outcome, decision.Outcome);
        Assert.Equal(outcome == "accepted", decision.Accepted);
        if (outcome == "tests-pass") Assert.Contains("these tests already pass, so they do not describe new behaviour; test what this step must make true", decision.Feedback);
        if (outcome == "no-test-ran") Assert.Contains("no test ran: if the tests cannot import the code under test, say so with report_blocker", decision.Feedback);
    }

    [Fact]
    public void Changed_implementation_is_refused_even_with_a_real_failure()
    {
        var decision = TestFirst.Evaluate(Failed, ["tests/LimitsTests.cs", "src/limits.cs"]);
        Assert.Equal("non-test-changed", decision.Outcome);
        Assert.Contains("src/limits.cs", decision.Feedback);
    }

    [Fact]
    public void Unknown_change_evidence_is_refused() => Assert.Equal("unreadable", TestFirst.Evaluate(Failed, null).Outcome);

    [Fact]
    public void A_step_that_changed_no_files_is_refused_even_with_a_real_failure()
    {
        TestFirstDecision decision = TestFirst.Evaluate(Failed, []);
        Assert.Equal("no-test-changes", decision.Outcome);
        Assert.False(decision.Accepted);
        Assert.Equal("no test file was written or changed in this step: write the tests this step names", decision.Feedback);
    }

    [Fact]
    public async Task Real_node_test_output_identifies_assertion_failures_and_refuses_module_load_failures()
    {
        using var folder = new ScratchFolder("fleet-test-output-");
        File.WriteAllText(Path.Combine(folder, "limits.test.mjs"), "import test from 'node:test'; import assert from 'node:assert/strict'; test('rejects zero', () => assert.equal(0, 1));");
        string failed = await TestGit.RunShellAsync("node --test --test-reporter=tap limits.test.mjs", folder, default);
        Assert.Equal("accepted", TestFirst.Evaluate(failed, ["limits.test.mjs"]).Outcome);
        File.WriteAllText(Path.Combine(folder, "limits.test.mjs"), "import './missing-module.mjs';");
        string broken = await TestGit.RunShellAsync("node --test --test-reporter=tap limits.test.mjs", folder, default);
        Assert.Equal("no-test-ran", TestFirst.Evaluate(broken, ["limits.test.mjs"]).Outcome);
    }

    [Fact]
    public void Off_planning_text_is_identical_and_on_appends_the_shape()
    {
        string off = PlanGate.PlanningInstructions(null, testFirst: TestFirstMode.Off);
        Assert.Equal(PlanGate.PlanningInstructions(null), off);
        // Both calls above run the same code, so what the off text must not contain is checked on its own.
        Assert.DoesNotContain(PlanTestsStepPrompt.PlanningRules, off);
        Assert.DoesNotContain("\"kind\" field is the string \"tests\"", off);
        string rules = PlanGate.PlanningInstructions(null, testFirst: TestFirstMode.On);
        Assert.StartsWith(off, rules);
        Assert.Contains("\"kind\" field is the string \"tests\"", rules);
        Assert.Contains("skeleton", rules);
        Assert.Contains("last step", rules);
    }

    private static PlanStepInput Step(string[]? files, string? kind = null, string? verify = "dotnet test", string detail = "Add behaviour") =>
        new("Work", detail, files, verify, Kind: kind);

    private static IReadOnlyList<string> Problems(params PlanStepInput[] steps) =>
        PlanReview.Problems(ScratchPaths.AnyExistingFolder, steps, _ => true, TestFirstMode.On);

    [Fact]
    public void Skeleton_tests_implementation_shape_is_valid()
    {
        Assert.Empty(Problems(
            Step(["src/limits.cs"], verify: "dotnet build", detail: "Create a skeleton whose bodies throw not implemented"),
            Step(["tests/LimitsTests.cs"], "tests"), Step(["src/limits.cs"])));
    }

    // node --check parses JavaScript only: for TypeScript it checks nothing, so it cannot prove a skeleton builds.
    [Theory]
    [InlineData("node --check src/limits.js", "src/limits.js", true)]
    [InlineData("node --check src/limits.mjs", "src/limits.mjs", true)]
    [InlineData("node --check src/limits.cjs", "src/limits.cjs", true)]
    [InlineData("node --check src/limits.ts", "src/limits.ts", false)]
    [InlineData("node --check src/limits.tsx", "src/limits.tsx", false)]
    [InlineData("npx tsc --noEmit", "src/limits.ts", true)]
    public void Skeleton_check_must_really_check_the_file_type(string verify, string file, bool accepted)
    {
        IReadOnlyList<string> problems = Problems(
            Step([file], verify: verify, detail: "Create a skeleton whose bodies throw not implemented"),
            Step(["tests/LimitsTests.ts"], "tests"), Step([file]));
        if (accepted)
            Assert.DoesNotContain(problems, problem => problem.StartsWith("Step 1 ", StringComparison.Ordinal));
        else
            Assert.Contains(problems, problem => problem.StartsWith("Step 1 ", StringComparison.Ordinal) && problem.Contains("needs an earlier tests step"));
    }

    private static PlanStep RunStep(int id, string detail, string verify, string? kind = null) =>
        new(id, $"step {id}", detail, ["src/alerts.ts"], verify, "standard", StepStatus.Running, null, 1, null, null, Kind: kind);

    // Against a skeleton whose bodies only throw, nearly every new test fails; a tests step that mostly passes against one is flagged.
    [Theory]
    [InlineData("Create a skeleton whose bodies throw \"not implemented\"", 11, 2, true)]
    [InlineData("Create a skeleton whose bodies throw \"not implemented\"", 11, 6, false)]
    [InlineData("Create a skeleton whose bodies throw \"not implemented\"", 11, 11, false)]
    [InlineData("Add the alert store", 11, 2, false)]
    public void A_tests_step_that_mostly_passes_after_a_skeleton_is_flagged(string skeletonDetail, int executed, int failing, bool flagged)
    {
        PlanStep[] steps = [RunStep(1, skeletonDetail, "npx tsc --noEmit"), RunStep(2, "Write the alert tests", "node --import tsx --test test/alerts.test.ts", "tests")];
        var decision = new TestFirstDecision("accepted", executed, failing, "");

        Assert.Equal(flagged, TestFirst.SkeletonLooksImplemented(steps, steps[1], decision));
        Assert.False(TestFirst.SkeletonLooksImplemented(steps, steps[1], decision with { Outcome = "build-error" }));
    }

    [Theory]
    [InlineData("export function limit(n: number): number {\n  throw new Error(\"not implemented\");\n}")]
    [InlineData("export function limit(n) { throw new Error('Not implemented'); }")]
    [InlineData("public int Limit(int n) => throw new NotImplementedException();")]
    [InlineData("def limit(n):\n    raise NotImplementedError")]
    [InlineData("func Limit(n int) int {\n\tpanic(\"not implemented\")\n}")]
    [InlineData("fn limit(n: u32) -> u32 {\n    todo!()\n}")]
    [InlineData("fn limit(n: u32) -> u32 {\n    unimplemented!()\n}")]
    public void A_body_that_throws_not_implemented_is_found(string text) => Assert.True(TestFirst.HasNotImplementedBody(text));

    [Theory]
    [InlineData("export function limit(n: number): number {\n  if (n <= 0) throw new RangeError(\"zero\");\n  return n;\n}")]
    [InlineData("public int Limit(int n) => n > 0 ? n : throw new ArgumentOutOfRangeException(nameof(n));")]
    [InlineData("def limit(n):\n    return max(n, 1)")]
    [InlineData("export interface Limits { max: number; }")]
    public void Real_code_has_no_not_implemented_body(string text) => Assert.False(TestFirst.HasNotImplementedBody(text));

    [Theory]
    [InlineData("Create a skeleton whose bodies throw \"not implemented\"", "npx tsc --noEmit", true)]
    [InlineData("Create a skeleton whose bodies throw not implemented", "dotnet build", true)]
    [InlineData("Create a skeleton whose bodies throw not implemented", "npm test", false)]
    [InlineData("Add the alert store", "npx tsc --noEmit", false)]
    public void A_skeleton_step_is_known_by_its_text_and_its_build_check(string detail, string verify, bool skeleton) =>
        Assert.Equal(skeleton, TestFirst.IsSkeletonStep(RunStep(1, detail, verify)));

    [Theory]
    [InlineData("unknown")]
    [InlineData("TESTS")]
    public void Unknown_kinds_are_refused_only_when_on(string kind)
    {
        PlanStepInput[] steps = [Step([], kind), Step([])];
        Assert.Contains(Problems(steps), problem => problem.Contains("unknown kind"));
        Assert.Empty(PlanReview.Problems(ScratchPaths.AnyExistingFolder, steps, _ => true));
    }

    [Fact]
    public void Tests_step_requires_files_test_paths_a_check_and_an_ordinary_final_step()
    {
        Assert.Contains(Problems(Step([], "tests"), Step([])), p => p.Contains("no files"));
        Assert.Contains(Problems(Step(["src/limits.cs"], "tests"), Step([])), p => p.Contains("not a test path"));
        Assert.Contains(Problems(Step(["tests/LimitsTests.cs"], "tests", null), Step([])), p => p.Contains("verify command"));
        Assert.Contains(Problems(Step(["tests/LimitsTests.cs"], "tests")), p => p.Contains("last step"));
        Assert.Contains(Problems(Step(["src/limits.cs"])), p => p.Contains("earlier tests step"));
        Assert.Contains(Problems(Step(["src/limits.cs"])), p => p.Contains("\"kind\" field is the string \"tests\""));
    }

    [Fact]
    public void Kind_survives_parse_store_reload_and_markdown()
    {
        using var folder = new ScratchFolder("fleet-kind-", ScratchTeardown.IfExists);
        var inputs = PlanArguments.ToSteps(JsonSerializer.SerializeToElement(new[] { new { title = "Write limits tests", detail = "Cover zero", files = new[] { "tests/LimitsTests.cs" }, kind = "tests" } }));
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["FLEET_PLANS_DIR"] = folder }).Build();
        var store = new FleetPlanStore(configuration);
        PlanRecord plan = store.Create(new PlanDraft("Limits", "Reject zero", null, [], [], [], null, null, inputs));
        PlanRecord read = new FleetPlanStore(configuration).Get(plan.Id)!;
        Assert.Equal("tests", read.Steps[0].Kind);
        Assert.Contains("Kind: tests", PlanDocuments.ToMarkdown(read));
        Assert.Null(JsonSerializer.Deserialize<PlanStepInput>("{\"Title\":\"Old\",\"Detail\":\"Old\"}")!.Kind);
    }

    private const string SearchTest = "test/search.test.ts";
    private const string UndeclaredCall = """
        import { test } from "node:test";
        import assert from "node:assert/strict";
        import { createApp } from "../src/server/app";

        // searchSymbols is the pure match function.
        test("searchSymbols: prefix match on symbol", () => {
          const results = searchSymbols("AP", symbols());
          assert.equal(results.length, 2, `searchSymbols found ${results.length}`);
        });
        """;

    // One failing test as node's spec reporter prints it: the error with its first stack frame, then the runner's own frames.
    private static string SpecFailure(string error, string frame) => $"""
        Exit code: 1
        --- stdout ---
        ✖ searchSymbols: prefix match on symbol (0.6833ms)
        ℹ tests 1
        ℹ suites 0
        ℹ pass 0
        ℹ fail 1
        ℹ cancelled 0
        ℹ skipped 0
        ℹ todo 0
        ℹ duration_ms 76.5974

        ✖ failing tests:

        test at test\search.test.ts:1:478
        ✖ searchSymbols: prefix match on symbol (0.6833ms)
          {error}
              at {frame}
              at Test.runInAsyncScope (node:internal/test_runner/test:896:14)
              at Test.run (node:internal/test_runner/test:1446:25)
        """;

    private const string UndefinedError = "ReferenceError [Error]: searchSymbols is not defined";
    private const string TestFrame = @"TestContext.<anonymous> (C:\work\project\test\search.test.ts:7:19)";

    private static TestFirstDecision DecideNames(string output, string testText)
    {
        TestFirstDecision decision = TestFirst.Evaluate(output, [SearchTest]);
        Assert.Equal("accepted", decision.Outcome);
        return TestFirst.RefuseUndeclaredNames(decision, output, [new TestFileText(SearchTest, testText)]);
    }

    [Theory]
    [InlineData(UndefinedError, TestFrame)]
    [InlineData("ReferenceError: searchSymbols is not defined", "file:///C:/work/project/test/search.test.ts:7:19")]
    [InlineData("ReferenceError: searchSymbols is not defined", "async TestContext.<anonymous> (/home/worker/project/test/search.test.ts:7:19)")]
    [InlineData("ReferenceError: searchSymbols is not defined", @"TestContext.<anonymous> (test\search.test.ts:7:19)")]
    public void A_test_that_calls_a_name_it_never_imports_is_refused(string error, string frame)
    {
        TestFirstDecision decision = DecideNames(SpecFailure(error, frame), UndeclaredCall);

        Assert.Equal("undeclared-name", decision.Outcome);
        Assert.False(decision.Accepted);
        Assert.Equal((1, 1), (decision.Executed, decision.Failing));
        Assert.Contains("`searchSymbols` in test/search.test.ts", decision.Feedback);
        Assert.Contains("const { searchSymbols } = await import(", decision.Feedback);
    }

    [Fact]
    public void A_name_the_tap_reporter_says_is_undefined_is_refused_too()
    {
        const string output = """
            Exit code: 1
            TAP version 13
            # Subtest: searchSymbols: prefix match on symbol
            not ok 1 - searchSymbols: prefix match on symbol
              ---
              duration_ms: 0.4633
              type: 'test'
              location: 'C:\\work\\project\\test\\search.test.ts:6:1'
              failureType: 'testCodeFailure'
              error: 'searchSymbols is not defined'
              code: 'ERR_TEST_FAILURE'
              name: 'ReferenceError'
              stack: |-
                TestContext.<anonymous> (file:///C:/work/project/test/search.test.ts:7:19)
                Test.runInAsyncScope (node:internal/test_runner/test:896:14)
              ...
            1..1
            # tests 1
            # pass 0
            # fail 1
            # skipped 0
            """;

        Assert.Equal("undeclared-name", DecideNames(output, UndeclaredCall).Outcome);
    }

    [Theory]
    // The source module's own missing name.
    [InlineData(UndefinedError, @"search (C:\work\project\src\server\search.ts:3:10)")]
    // Code the test evaluates, in this process or in a browser page.
    [InlineData(UndefinedError, @"eval (eval at <anonymous> (C:\work\project\test\search.test.ts:7:19), <anonymous>:3:1)")]
    [InlineData(UndefinedError, "evalmachine.<anonymous>:1:1")]
    [InlineData("Error: page.evaluate: ReferenceError: searchSymbols is not defined", TestFrame)]
    // Another test file, and a file whose name only ends the same.
    [InlineData(UndefinedError, @"TestContext.<anonymous> (C:\work\project\test\other.test.ts:7:19)")]
    [InlineData(UndefinedError, @"TestContext.<anonymous> (C:\work\project\mytest\search.test.ts:7:19)")]
    // Errors that say something else about the name.
    [InlineData("TypeError: searchSymbols is not a function", TestFrame)]
    [InlineData("ReferenceError: Cannot access 'searchSymbols' before initialization", TestFrame)]
    public void An_error_that_is_not_the_test_files_own_missing_name_is_accepted(string error, string frame) =>
        Assert.Equal("accepted", DecideNames(SpecFailure(error, frame), UndeclaredCall).Outcome);

    [Theory]
    [InlineData("import searchSymbols from '../src/search';")]
    [InlineData("import { searchSymbols } from '../src/search';")]
    [InlineData("import {\n  type Match,\n  find as searchSymbols,\n} from '../src/search';")]
    [InlineData("import * as searchSymbols from '../src/search';")]
    [InlineData("const { searchSymbols } = await import('../src/search.ts');")]
    [InlineData("const { find: searchSymbols = null, other } = await import('../src/search.ts');")]
    [InlineData("let limit, searchSymbols;\nbefore(async () => { ({ searchSymbols } = await import('../src/search.ts')); });")]
    [InlineData("const [searchSymbols] = loaded;")]
    [InlineData("const searchSymbols = (await import('../src/search.ts')).searchSymbols;")]
    [InlineData("let searchSymbols: (query: string) => string[];")]
    [InlineData("function searchSymbols(query: string) { return [query]; }")]
    [InlineData("async function* searchSymbols(query: string) { yield query; }")]
    [InlineData("declare function searchSymbols(query: string): string[];")]
    [InlineData("class searchSymbols {}")]
    [InlineData("const run = (searchSymbols) => searchSymbols('AP');")]
    [InlineData("const run = searchSymbols => searchSymbols('AP');")]
    [InlineData("function run(first: string, searchSymbols: Search) { return searchSymbols(first); }")]
    [InlineData("function run(...searchSymbols) { return searchSymbols.length; }")]
    [InlineData("try { run(); } catch (searchSymbols) { searchSymbols.message; }")]
    // The code under test may define the name as a global once it exists.
    [InlineData("globalThis.searchSymbols = undefined;")]
    [InlineData("import '../src/web/board.js';")]
    [InlineData("test('loads', async () => {\n  await import('../src/web/board.js');\n});")]
    [InlineData("vm.runInThisContext(readFileSync('src/web/board.js', 'utf8'));")]
    public void A_name_the_test_file_may_declare_is_accepted(string declaration) =>
        Assert.Equal("accepted", DecideNames(SpecFailure(UndefinedError, TestFrame), declaration + "\n" + UndeclaredCall).Outcome);

    [Theory]
    [InlineData("document")]
    [InlineData("localStorage")]
    [InlineData("fetch")]
    public void A_global_of_another_runtime_is_accepted(string name) =>
        Assert.Equal("accepted", DecideNames(SpecFailure($"ReferenceError: {name} is not defined", TestFrame), $"test('reads', () => {{ {name}.open('a'); }});").Outcome);

    [Fact]
    public void A_test_file_whose_text_is_not_known_or_not_a_script_is_accepted()
    {
        string output = SpecFailure(UndefinedError, TestFrame);
        TestFirstDecision decision = TestFirst.Evaluate(output, [SearchTest]);

        Assert.Same(decision, TestFirst.RefuseUndeclaredNames(decision, output, []));
        Assert.Same(decision, TestFirst.RefuseUndeclaredNames(decision, output, [new TestFileText("test/search.py", UndeclaredCall)]));
    }

    [Theory]
    [InlineData("const files = require('node:fs').readdirSync('.');", false)]
    [InlineData("const require = createRequire(import.meta.url);\nconst files = require('node:fs').readdirSync('.');", true)]
    [InlineData("if (typeof require === 'function') require('node:fs');", true)]
    [InlineData("assert.throws(() => save({}), /require.+name/);", true)]
    [InlineData("assert.match(message, /we require (a|one) name/);", true)]
    [InlineData("const fake = { require(id) { return modules[id]; } };", true)]
    [InlineData("const text = `${names.map(name => `const x = require('${name}')`)}`;", true)]
    [InlineData("output.split(/`/); scan(`const a = require('b')`);", true)]
    [InlineData("try { files = require('node:fs'); } catch { files = await import('node:fs'); }", true)]
    [InlineData("try { const { readFileSync } = require('node:fs'); read = readFileSync; } catch { read = null; }", true)]
    [InlineData("try { if (a) { b(); } files = require('node:fs'); } catch { files = null; }", true)]
    [InlineData("try { files = require('node:fs'); } finally { clean(); }", false)]
    [InlineData("// no require('node:fs') here\nconst files = readdirSync('.');", true)]
    public void A_module_test_may_only_call_require_when_it_declares_it(string testText, bool accepted)
    {
        TestFirstDecision decision = TestFirst.Evaluate(SpecFailure("TypeError: search is not a function", TestFrame), [SearchTest]);

        Assert.Equal(accepted, TestFirst.RefuseRequireInModules(decision, [new TestFileText(SearchTest, testText)]).Accepted);
    }

    [Fact]
    public void A_module_that_does_not_exist_yet_is_a_failing_test_when_it_is_loaded_inside_the_test()
    {
        string output = SpecFailure(
            @"Error [ERR_MODULE_NOT_FOUND]: Cannot find module 'C:\work\project\src\server\search.ts' imported from C:\work\project\test\search.test.ts",
            "finalizeResolution (node:internal/modules/esm/resolve:271:11)");

        Assert.Equal("accepted", DecideNames(output, "const { searchSymbols } = await import('../src/server/search.ts');").Outcome);
    }

    private const string StaticImportOfMissingModule = """
        Exit code: 1
        --- stdout ---
        node:internal/modules/esm/resolve:271
            throw new ERR_MODULE_NOT_FOUND(
                  ^

        Error [ERR_MODULE_NOT_FOUND]: Cannot find module 'src\server\search' imported from test\search.test.ts
            at finalizeResolution (node:internal/modules/esm/resolve:271:11) {
          code: 'ERR_MODULE_NOT_FOUND',
          url: 'src/server/search'
        }

        Node.js v24.16.0
        ✖ test\search.test.ts (507.5231ms)
        ℹ tests 1
        ℹ suites 0
        ℹ pass 0
        ℹ fail 1
        ℹ skipped 0
        """;

    [Theory]
    [InlineData(StaticImportOfMissingModule, "test/search.test.ts", "build-error", true)]
    [InlineData("Exit code: 1\nerror CS1002: ; expected\nBuild FAILED", "tests/LimitsTests.cs", "build-error", false)]
    [InlineData("Exit code: 1\nError [ERR_MODULE_NOT_FOUND]: Cannot find module 'src/search.mjs'\n# tests 1\n# fail 1", "test/search.test.mjs", "no-test-ran", true)]
    [InlineData("Exit code: 1\nModuleNotFoundError: missing", "tests/test_search.py", "no-test-ran", false)]
    public void A_script_test_that_did_not_load_is_told_to_import_the_missing_module_inside_each_test(string output, string testFile, string outcome, bool told)
    {
        TestFirstDecision decision = TestFirst.Evaluate(output, [testFile]);

        Assert.Equal(outcome, decision.Outcome);
        Assert.Equal(told, decision.Feedback.Contains("load a module that does not exist yet with `await import()` inside each test"));
    }

    [Fact]
    public void The_tests_step_prompt_says_how_to_load_a_module_that_does_not_exist_yet() =>
        Assert.Contains("In JavaScript and TypeScript, load a module that does not exist yet with `await import()` inside each test", PlanTestsStepPrompt.Addendum);
}
