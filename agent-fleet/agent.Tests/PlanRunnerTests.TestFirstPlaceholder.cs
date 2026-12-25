namespace AgentFleet.Tests;

// The fail-first acceptance refuses a tests step whose test file is a placeholder, and keeps accepting a file of real tests.
public sealed partial class PlanRunnerTestsTestFirst : PlanRunnerTestBase
{
    private const string PlaceholderLimitTests = "using Xunit;\npublic class LimitTests\n{\n    [Fact]\n    public void Rejects_zero()\n    {\n        Assert.True(false);\n    }\n}\n";
    private const string RealFailingLimitTests = "using Xunit;\npublic class LimitTests\n{\n    [Fact]\n    public void Rejects_zero()\n    {\n        Assert.Equal(1, Limit.Check(0));\n    }\n}\n";

    [Fact]
    public async Task Test_first_A_placeholder_tests_step_is_refused_and_the_feedback_says_why()
    {
        string project = NewGitProject();
        await ScratchProject.RunAsync(project, async () =>
        {
            var setup = WorkerPlan(project, TestsStep());
            var fake = WritesTestRounds(project, "tests/LimitTests.cs", PlaceholderLimitTests, RealFailingLimitTests);
            await TestFirstRunner(new WriterAgent(fake), new FakeWorkerWorkspaceManager(NothingToRecover),
                setup.Options, setup.Health, () => TestsFailOutput).RunPlanAsync(setup.Plan.Id, default);
            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.Equal(PlanStatus.Done, after.Status);
            Assert.True(fake.Calls.Count > 1);
            Assert.Equal(["placeholder", "accepted"], AcceptedOutcomes(after));
            Assert.Contains("These tests fail by construction", fake.Calls[1].Prompt);
            Assert.Contains("tests/LimitTests.cs line 7: Assert.True(false);", fake.Calls[1].Prompt);
        });
    }

    [Fact]
    public async Task Test_first_A_placeholder_refusal_is_not_marked_as_covering_a_requirement()
    {
        string project = NewGitProject();
        await ScratchProject.RunAsync(project, async () =>
        {
            var setup = WorkerPlan(project, LimitTestsStep());
            Store.Update(setup.Plan.Id, current => current with { Requirements = PlanRequirementsOf("Rejects zero", "Rejects negatives") });
            // The placeholder names the first requirement, and the second requirement has no test at all. The refusal must come
            // first, so the outcome is the placeholder one and not the uncovered one.
            var fake = WritesTestRounds(project, "tests/LimitTests.cs", PlaceholderLimitTests.Replace("Rejects_zero", "R1_rejects_zero"));
            await TestFirstRunner(new WriterAgent(fake), new FakeWorkerWorkspaceManager(NothingToRecover),
                setup.Options, setup.Health, () => TestsFailOutput).RunPlanAsync(setup.Plan.Id, default);
            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.NotEqual(StepStatus.Done, after.Steps[0].Status);
            Assert.NotEmpty(AcceptedOutcomes(after));
            Assert.All(AcceptedOutcomes(after), outcome => Assert.Equal("placeholder", outcome));
            Assert.All(after.Requirements!, requirement => Assert.Empty(requirement.CoveredBy));
        });
    }

    [Fact]
    public async Task Test_first_A_tests_step_of_real_failing_tests_is_still_accepted()
    {
        string project = NewGitProject();
        await ScratchProject.RunAsync(project, async () =>
        {
            var setup = WorkerPlan(project, TestsStep());
            var fake = WritesTestRounds(project, "tests/LimitTests.cs", RealFailingLimitTests);
            await TestFirstRunner(new WriterAgent(fake), new FakeWorkerWorkspaceManager(NothingToRecover),
                setup.Options, setup.Health, () => TestsFailOutput).RunPlanAsync(setup.Plan.Id, default);
            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.Equal(PlanStatus.Done, after.Status);
            Assert.Equal(["accepted"], AcceptedOutcomes(after));
        });
    }

    [Fact]
    public async Task Test_first_A_tests_step_that_uses_an_undeclared_name_is_refused_until_it_loads_it()
    {
        const string output = "Exit code: 1\n✖ rejects zero (1ms)\nℹ tests 1\nℹ fail 1\n\n✖ rejects zero (1ms)\n" +
            "  ReferenceError: checkLimit is not defined\n      at TestContext.<anonymous> (test/limit.test.ts:1:40)\n";
        const string undeclared = "test('rejects zero', () => assert.equal(checkLimit(0), false));\n";
        const string loaded = "test('rejects zero', async () => {\n  const { checkLimit } = await import('../src/limit.ts');\n  assert.equal(checkLimit(0), false);\n});\n";
        string project = NewGitProject();
        await ScratchProject.RunAsync(project, async () =>
        {
            var setup = WorkerPlan(project, LimitTestsStep("test/limit.test.ts"));
            var fake = WritesTestRounds(project, "test/limit.test.ts", undeclared, loaded);
            await TestFirstRunner(new WriterAgent(fake), new FakeWorkerWorkspaceManager(NothingToRecover),
                setup.Options, setup.Health, () => output).RunPlanAsync(setup.Plan.Id, default);
            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.Equal(["undeclared-name", "accepted"], AcceptedOutcomes(after));
            Assert.Contains("`checkLimit` in test/limit.test.ts", fake.Calls[1].Prompt);
        });
    }

    [Fact]
    public async Task Test_first_Tests_that_only_search_the_source_text_are_sent_back_once()
    {
        const string output = "Exit code: 1\n✖ rejects zero (1ms)\nℹ tests 1\nℹ fail 1\n";
        const string searches = "test('rejects zero', () => {\n  const text = readFileSync('src/limit.ts', 'utf8');\n  assert.ok(text.includes('zero'));\n});\n";
        string project = NewGitProject();
        await ScratchProject.RunAsync(project, async () =>
        {
            PlanStepInput tests = LimitTestsStep("test/limit.test.ts");
            var setup = WorkerPlan(project, tests with { Files = ["test/limit.test.ts", "src/limit.ts"] });
            var fake = WritesTestRounds(project, "test/limit.test.ts", searches, searches + "// again\n");
            await TestFirstRunner(new WriterAgent(fake), new FakeWorkerWorkspaceManager(NothingToRecover),
                setup.Options, setup.Health, () => output).RunPlanAsync(setup.Plan.Id, default);
            Assert.Equal(["source-text", "accepted"], AcceptedOutcomes(Store.Get(setup.Plan.Id)!));
            Assert.Contains("test/limit.test.ts line 2 reads src/limit.ts", fake.Calls[1].Prompt);
        });
    }

    // The model never really repairs the test: each rule sends the step back once and no more.
    [Fact]
    public async Task Test_first_Tests_that_only_read_the_page_or_put_the_behaviour_off_are_sent_back_once_each()
    {
        const string output = "Exit code: 1\n✖ the menu opens with the arrow keys (1ms)\nℹ tests 1\nℹ fail 1\n";
        const string reads = "test('the menu opens with the arrow keys', () => {\n  const html = readFileSync('src/web/index.html', 'utf8');\n" +
            "  // For now, just verify the structure\n  assert.match(html, /tabindex/);\n});\n";
        string project = NewGitProject();
        await ScratchProject.RunAsync(project, async () =>
        {
            var setup = WorkerPlan(project, LimitTestsStep("test/menu.test.ts") with { Files = ["test/menu.test.ts", "src/web/index.html"] });
            var fake = WritesTestRounds(project, "test/menu.test.ts", reads, reads + "// again\n", reads + "// and again\n");
            await TestFirstRunner(new WriterAgent(fake), new FakeWorkerWorkspaceManager(NothingToRecover),
                setup.Options, setup.Health, () => output).RunPlanAsync(setup.Plan.Id, default);
            Assert.Equal(["page-text", "postponed", "accepted"], AcceptedOutcomes(Store.Get(setup.Plan.Id)!));
            Assert.Contains("test/menu.test.ts line 1: test('the menu opens with the arrow keys'", fake.Calls[1].Prompt);
            Assert.Contains("test/menu.test.ts line 3: // For now, just verify the structure", fake.Calls[2].Prompt);
        });
    }

    [Fact]
    public async Task Test_first_Tests_with_an_assertion_that_cannot_fail_are_sent_back_once()
    {
        const string output = "Exit code: 1\n✖ enter adds the result (1ms)\nℹ tests 1\nℹ fail 1\n";
        const string empty = "test('enter adds the result', () => {\n  assert.equal(marked(), 1);\n  assert.ok(true, 'placeholder');\n});\n";
        string project = NewGitProject();
        await ScratchProject.RunAsync(project, async () =>
        {
            var setup = WorkerPlan(project, LimitTestsStep("test/menu.test.ts"));
            var fake = WritesTestRounds(project, "test/menu.test.ts", empty, empty + "// again\n");
            await TestFirstRunner(new WriterAgent(fake), new FakeWorkerWorkspaceManager(NothingToRecover),
                setup.Options, setup.Health, () => output).RunPlanAsync(setup.Plan.Id, default);
            Assert.Equal(["empty-assertion", "accepted"], AcceptedOutcomes(Store.Get(setup.Plan.Id)!));
            Assert.Contains("test/menu.test.ts line 3: assert.ok(true, 'placeholder'); in test('enter adds the result'", fake.Calls[1].Prompt);
        });
    }

    [Fact]
    public async Task Test_first_Tests_that_leave_something_open_are_sent_back_once()
    {
        const string output = "Exit code: 1\n✖ the cards are sorted (1ms)\n[open-after-tests] Timeout, Timeout\nℹ tests 1\nℹ fail 1\n";
        const string test = "test('the cards are sorted', () => {\n  assert.deepEqual(order(loadBoard()), ['A', 'B']);\n});\n";
        string project = NewGitProject();
        await ScratchProject.RunAsync(project, async () =>
        {
            var setup = WorkerPlan(project, LimitTestsStep("test/board.test.ts"));
            var fake = WritesTestRounds(project, "test/board.test.ts", test, test + "// again\n");
            await TestFirstRunner(new WriterAgent(fake), new FakeWorkerWorkspaceManager(NothingToRecover),
                setup.Options, setup.Health, () => output).RunPlanAsync(setup.Plan.Id, default);
            Assert.Equal(["left-open", "accepted"], AcceptedOutcomes(Store.Get(setup.Plan.Id)!));
            Assert.Contains("still open after the last one (Timeout, Timeout)", fake.Calls[1].Prompt);
        });
    }

    [Theory]
    [InlineData("node --test test/limit.test.ts", "test/limit.test.ts", true)]
    [InlineData("node --test", "test/limit.test.mts", true)]
    [InlineData("node --test", "test/test-limit.js", true)]
    [InlineData("node --test test/limits.js", "test/limits.js", true)]
    [InlineData("node --test", "test/fixtures/legacy.js", false)]
    public void Only_a_file_that_the_test_runner_runs_is_held_to_its_rules(string check, string path, bool runs) =>
        Assert.Equal(runs, TestRunnerKind.RunsFile(check, path));

    // The behaviour is missing, so the test stops before it reaches require: the output does not show that it can never pass.
    [Theory]
    [InlineData("module", "node --test test/limit.test.ts", new[] { "undeclared-name", "accepted" })]
    [InlineData("commonjs", "node --test test/limit.test.ts", new[] { "accepted" })]
    [InlineData("module", "npx vitest run test/limit.test.ts", new[] { "accepted" })]
    public async Task Test_first_A_tests_step_that_calls_require_in_an_ES_module_is_refused(string type, string check, string[] outcomes)
    {
        const string output = "Exit code: 1\n✖ rejects zero (1ms)\nℹ tests 1\nℹ fail 1\n\n✖ rejects zero (1ms)\n" +
            "  TypeError: checkLimit is not a function\n      at TestContext.<anonymous> (test/limit.test.ts:3:10)\n";
        const string required = "test('rejects zero', async () => {\n  const { checkLimit } = await import('../src/limit.ts');\n" +
            "  assert.equal(checkLimit(0), false);\n  const files = require('node:fs').readdirSync('.');\n});\n";
        string project = NewGitProject();
        await ScratchProject.RunAsync(project, async () =>
        {
            File.WriteAllText(Path.Combine(project, "package.json"), $$"""{ "type": "{{type}}" }""");
            var setup = WorkerPlan(project, LimitTestsStep("test/limit.test.ts") with { Verify = check });
            var fake = WritesTestRounds(project, "test/limit.test.ts", required, required.Replace("require('node:fs')", "(await import('node:fs'))"));
            await TestFirstRunner(new WriterAgent(fake), new FakeWorkerWorkspaceManager(NothingToRecover),
                setup.Options, setup.Health, () => output).RunPlanAsync(setup.Plan.Id, default);
            Assert.Equal(outcomes, AcceptedOutcomes(Store.Get(setup.Plan.Id)!));
        });
    }

    // A static import of a name the script does not export stops the file, so no test runs at all.
    [Theory]
    [InlineData("Exit code: 1\n✖ labels a card (1ms)\nℹ tests 1\nℹ fail 1\n")]
    [InlineData("Exit code: 1\nSyntaxError: The requested module '../src/board.js' does not provide an export named 'cardLabel'\nℹ tests 0\nℹ fail 0\n")]
    public async Task Test_first_A_tests_step_that_imports_from_a_classic_script_is_told_before_and_refused(string firstOutput)
    {
        const string imports = "import { cardLabel } from '../src/board.js';\ntest('labels a card', () => assert.equal(cardLabel(1), 'one'));\n";
        const string runs = "test('labels a card', () => {\n  const context = createContext({});\n" +
            "  runInContext(readFileSync('src/board.js', 'utf8'), context);\n  assert.equal(context.cardLabel(1), 'one');\n});\n";
        string project = NewGitProject();
        await ScratchProject.RunAsync(project, async () =>
        {
            File.WriteAllText(Path.Combine(project, "package.json"), """{ "type": "module" }""");
            File.WriteAllText(Path.Combine(project, "src", "board.js"), "const cards = new Map();\n");
            File.WriteAllText(Path.Combine(project, "src", "index.html"), "<script src=\"board.js\"></script>");
            TestGit.CommitAll(project, "page");
            var setup = WorkerPlan(project, LimitTestsStep("test/label.test.ts") with
            {
                Files = ["test/label.test.ts", "src/board.js"],
                Verify = "node --test test/label.test.ts"
            });
            var fake = WritesTestRounds(project, "test/label.test.ts", imports, runs);
            int checks = 0;
            await TestFirstRunner(new WriterAgent(fake), new FakeWorkerWorkspaceManager(NothingToRecover),
                setup.Options, setup.Health, () => checks++ == 0 ? firstOutput : "Exit code: 1\n✖ labels a card (1ms)\nℹ tests 1\nℹ fail 1\n")
                .RunPlanAsync(setup.Plan.Id, default);
            Assert.Equal(["classic-script", "accepted"], AcceptedOutcomes(Store.Get(setup.Plan.Id)!));
            Assert.Contains("src/board.js is a classic browser script (src/index.html loads it with a plain script tag)", fake.Calls[0].Prompt);
            Assert.Contains("test/label.test.ts imports src/board.js", fake.Calls[1].Prompt);
        });
    }
}
