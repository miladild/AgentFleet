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

}
