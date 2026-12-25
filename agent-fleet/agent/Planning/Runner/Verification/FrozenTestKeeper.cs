using System.Text.Json;

namespace AgentFleet;

/// <summary>
/// The test-first decision of a plan run and the frozen tests. The tests step decides what it accepts, and the test
/// files it accepts are frozen. The freezing, putting back and healing of those files is in
/// FrozenTestKeeper.Freeze.cs.
/// </summary>
internal sealed partial class FrozenTestKeeper
{
    private readonly IFrozenTestRunStore _store;
    private readonly PlanStepRunner _commands;
    private readonly ILogger _logger;
    private readonly PlanRunnerOptions _options;

    /// <summary>
    /// The test-first and frozen-test rules of one runner. They read and write the store, run the frozen tests through the plan tools,
    /// and log a copy that cannot be put back. The runner passes its own options, so the test-first mode is the runner's.
    /// </summary>
    internal FrozenTestKeeper(IFrozenTestRunStore store, PlanStepRunner commands, ILogger logger, PlanRunnerOptions options)
    {
        _store = store;
        _commands = commands;
        _logger = logger;
        _options = options;
    }

    /// <summary>
    /// Decides whether a tests step is accepted: refuses placeholder tests, tests that use an undeclared name,
    /// tests that import names from a classic browser script, tests that only read source text or a page,
    /// tests that say they leave their behaviour out, hold an assertion that cannot fail or leave something open (each of these once)
    /// and requirements that no test covers,
    /// records a test-first run event, and returns the step's completion.
    /// </summary>
    internal StepCompletion DecideTestsStep(RepairRound round, StepCompletion check, IReadOnlyList<string>? changedFiles)
    {
        PlanRecord plan = round.Site.Plan;
        PlanStep step = round.Site.Step;
        ModelAttemptResult model = round.Site.Model;
        TestFirstDecision decision = TestFirst.Evaluate(check.Output, changedFiles);
        // A placeholder file is refused before the requirement check, so a refused step is never marked as covering a requirement.
        decision = RefusePlaceholderTests(plan, step, changedFiles, decision);
        decision = RefuseUndeclaredNames(plan, step, check.Output, changedFiles, decision);
        decision = RefuseClassicScriptImports(plan, step, changedFiles, decision);
        decision = SendBackTestsThatRunNothing(plan, step, changedFiles, decision);
        decision = SendBackOnce(plan, step, decision, "left-open", OpenHandlePreload.ResourceFrom(check.Output) is { } open ? [open] : [], OpenHandlePreload.NewTestsFeedback);
        IReadOnlyList<PlanRequirement>? covered = null;
        if (decision.Accepted && plan.Requirements is { Count: > 0 } requirements && IsLastTestsStep(plan, step))
        {
            covered = RequirementCoverage.Apply(requirements, TestFilesOf(plan, step, changedFiles));
            decision = RefuseUncoveredRequirements(decision, covered);
        }

        bool skeletonImplemented = TestFirst.SkeletonLooksImplemented(plan.Steps, step, decision);
        if (skeletonImplemented)
        {
            _logger.LogWarning("Plan {PlanId} step {StepId}: {Passing} of {Executed} new tests already pass against the skeleton, so the skeleton step may have written the behaviour.",
                plan.Id, step.Id, decision.Executed - decision.Failing, decision.Executed);
        }

        StepEventScope testFirstAt = round.Scope;
        _store.AddEvent(testFirstAt.PlanId, testFirstAt.Event(RunEventKind.TestFirst,
                JsonSerializer.Serialize(new { outcome = decision.Outcome, executed = decision.Executed, failing = decision.Failing,
                    changedFiles = changedFiles?.Count, skeletonImplemented }))
            with { Node = model.ModelNode });
        if (decision.Accepted && covered is not null)
        {
            _store.Update(plan.Id, current => current with { Requirements = covered });
        }

        return new StepCompletion(decision.Accepted, decision.Feedback,
            decision.Accepted ? check.Output : decision.Feedback + "\n\n" + check.Output, check.Restored, check.ExitCode);
    }

    private static TestFirstDecision RefusePlaceholderTests(PlanRecord plan, PlanStep step, IReadOnlyList<string>? changedFiles, TestFirstDecision decision)
    {
        if (!decision.Accepted || changedFiles is null)
        {
            return decision;
        }

        IReadOnlyList<string> placeholders = [.. TestFilesOf(plan, step, changedFiles).SelectMany(file => PlaceholderTests.Find(file.Path, file.Text))];
        return placeholders.Count > 0
            ? new TestFirstDecision("placeholder", decision.Executed, decision.Failing, PlaceholderFeedback(placeholders))
            : decision;
    }

    // Only the files this step changed are judged: it cannot repair a test file that an earlier step wrote.
    private static IReadOnlyList<TestFileText> ChangedTests(PlanRecord plan, PlanStep step, IReadOnlyList<string> changedFiles)
    {
        var changed = changedFiles.Select(path => path.Replace('\\', '/')).ToHashSet(PathComparison.Comparer);
        return [.. TestFilesOf(plan, step, changedFiles).Where(file => changed.Contains(file.Path))];
    }

    private TestFirstDecision SendBackTestsThatRunNothing(PlanRecord plan, PlanStep step, IReadOnlyList<string>? changedFiles, TestFirstDecision decision)
    {
        if (!decision.Accepted || changedFiles is null)
        {
            return decision;
        }

        string[] planFiles = [.. plan.Steps.SelectMany(candidate => candidate.Files)];
        IReadOnlyList<TestFileText> tests = ChangedTests(plan, step, changedFiles);
        decision = SendBackOnce(plan, step, decision, "source-text", [.. tests.SelectMany(file => SourceTextTests.Find(file, planFiles))], SourceTextTests.Feedback);
        decision = SendBackOnce(plan, step, decision, "page-text", PageTextTests.Find(tests, planFiles), PageTextTests.Feedback);
        decision = SendBackOnce(plan, step, decision, "postponed", [.. tests.SelectMany(PostponedTests.Find)], PostponedTests.Feedback);
        return SendBackOnce(plan, step, decision, "empty-assertion", [.. tests.SelectMany(EmptyAssertionTests.Find)], EmptyAssertionTests.Feedback);
    }

    // Once only for each outcome: now and then the text of a file is all that can be tested, and a comment can be misread.
    private TestFirstDecision SendBackOnce(PlanRecord plan, PlanStep step, TestFirstDecision decision, string outcome,
        IReadOnlyList<string> found, Func<IReadOnlyList<string>, string> feedback)
    {
        bool sentBackBefore = _store.StepEventsSinceRetry(plan.Id, step.Id).Any(runEvent =>
            runEvent.Kind == RunEventKind.TestFirst && runEvent.Detail?.Contains($"\"{outcome}\"", StringComparison.Ordinal) == true);
        return decision.Accepted && found.Count > 0 && !sentBackBefore
            ? decision with { Outcome = outcome, Feedback = feedback(found) }
            : decision;
    }

    private static TestFirstDecision RefuseUndeclaredNames(PlanRecord plan, PlanStep step, string? output, IReadOnlyList<string>? changedFiles, TestFirstDecision decision)
    {
        if (!decision.Accepted || changedFiles is null)
        {
            return decision;
        }

        IReadOnlyList<TestFileText> changedTests = ChangedTests(plan, step, changedFiles);
        decision = TestFirst.RefuseUndeclaredNames(decision, output, changedTests);
        return TestRunnerKind.UsesNodeRunner(plan.WorkingDirectory, step.Verify)
            ? TestFirst.RefuseRequireInModules(decision, changedTests.Where(file =>
                TestRunnerKind.RunsFile(step.Verify, file.Path) && TestRunnerKind.IsModule(plan.WorkingDirectory, file.Path)))
            : decision;
    }

    // A static import of a missing name stops the whole file, so tests that did not run are judged as well.
    private static TestFirstDecision RefuseClassicScriptImports(PlanRecord plan, PlanStep step, IReadOnlyList<string>? changedFiles, TestFirstDecision decision)
    {
        if (decision.Outcome is not ("accepted" or "build-error" or "no-test-ran") || changedFiles is null ||
            string.IsNullOrWhiteSpace(plan.WorkingDirectory) || !TestRunnerKind.UsesNodeRunner(plan.WorkingDirectory, step.Verify))
        {
            return decision;
        }

        var project = new ClassicScriptProject(plan.WorkingDirectory, plan.Steps.SelectMany(candidate => candidate.Files), changedFiles);
        (string Test, ClassicScript Script)[] found = [.. ChangedTests(plan, step, changedFiles)
            .Where(file => TestRunnerKind.RunsFile(step.Verify, file.Path))
            .SelectMany(file => ClassicScripts.ImportedBy(project, file).Select(script => (file.Path, script)))];
        return found.Length > 0 ? decision with { Outcome = "classic-script", Feedback = ClassicScripts.Feedback(found) } : decision;
    }

    private static TestFirstDecision RefuseUncoveredRequirements(TestFirstDecision decision, IReadOnlyList<PlanRequirement> covered)
    {
        IReadOnlyList<PlanRequirement> uncovered = [.. covered.Where(requirement => requirement.CoveredBy.Count == 0)];
        return uncovered.Count > 0
            ? new TestFirstDecision("uncovered", decision.Executed, decision.Failing, RequirementCoverage.UncoveredFeedback(uncovered))
            : decision;
    }

    private static string PlaceholderFeedback(IReadOnlyList<string> placeholders) =>
        "These tests fail by construction and check nothing: " + string.Join("\n", placeholders.Take(5)) + ". " +
        "Write each test so that it calls the code the step will add and checks its real result (the inputs it passes and the value it expects); " +
        "it must fail now only because that behaviour is missing, and pass once it exists.";

    // Only the last tests step is held to the whole list: the tests of every tests step count toward it, and an earlier
    // tests step may cover a part of it.
    private static bool IsLastTestsStep(PlanRecord plan, PlanStep step) =>
        plan.Steps.Where(PlanTestsSteps.IsTestsKind).Select(candidate => candidate.Id).DefaultIfEmpty(0).Max() == step.Id;

    // The test files of every tests step, as the hub checkout holds them: a worker's edits are synced there before the check's
    // result is decided. The step being decided also counts the test files it changed, because a model may write its named
    // tests into a file the plan did not declare. A file that cannot be read is left out, so its requirements show as uncovered.
    private static IReadOnlyList<TestFileText> TestFilesOf(PlanRecord plan, PlanStep decided, IReadOnlyList<string>? changedFiles)
    {
        var files = new List<TestFileText>();
        if (string.IsNullOrWhiteSpace(plan.WorkingDirectory))
        {
            return files;
        }

        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(plan.WorkingDirectory));
        StringComparison comparison = PathComparison.Comparison;
        foreach (PlanStep step in plan.Steps.Where(PlanTestsSteps.IsTestsKind))
        {
            IEnumerable<string> paths = step.Files.Where(TestPaths.IsTestPath);
            if (step.Id == decided.Id && changedFiles is not null)
            {
                paths = paths.Concat(changedFiles.Where(TestPaths.IsTestPath));
            }

            StringComparer pathComparer = comparison == StringComparison.OrdinalIgnoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            foreach (string relative in paths.Select(path => path.Replace('\\', '/')).Distinct(pathComparer))
            {
                string path = Path.GetFullPath(Path.Combine(root, relative));
                if (!path.StartsWith(root + Path.DirectorySeparatorChar, comparison))
                {
                    continue;
                }

                try
                {
                    files.Add(new TestFileText(relative, File.ReadAllText(path)));
                }
                catch (Exception exception) when (FileErrors.IsExpected(exception))
                {
                    continue;
                }
            }
        }

        return files;
    }
}
