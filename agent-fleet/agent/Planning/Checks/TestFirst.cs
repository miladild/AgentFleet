using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>The test-first setting of a plan.</summary>
internal enum TestFirstMode
{
    /// <summary>The test-first rules do not apply.</summary>
    Off,

    /// <summary>The test-first rules apply: the tests come first and must fail on the missing behaviour.</summary>
    On
}

/// <summary>The outcome of judging a tests step's check: the outcome name, how many tests ran and failed, and the feedback the model is given.</summary>
internal sealed record TestFirstDecision(string Outcome, int Executed, int Failing, string Feedback)
{
    /// <summary>True when the outcome is accepted: the new tests ran and failed on the missing behaviour as required.</summary>
    public bool Accepted => Outcome == "accepted";
}

/// <summary>Judges the tests a test-first step wrote, and checks the layout of a plan's tests steps.</summary>
internal static partial class TestFirst
{
    /// <summary>Reads the FLEET_PLAN_TEST_FIRST setting; an unknown value is logged and treated as off.</summary>
    internal static TestFirstMode ParseMode(string? value, ILogger? logger)
    {
        string? trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed) || string.Equals(trimmed, "off", StringComparison.OrdinalIgnoreCase)) return TestFirstMode.Off;
        if (string.Equals(trimmed, "on", StringComparison.OrdinalIgnoreCase)) return TestFirstMode.On;
        logger?.LogWarning("Unknown FLEET_PLAN_TEST_FIRST value '{Value}'. Accepted values are: off, on. Ignoring it and using off.", value);
        return TestFirstMode.Off;
    }

    [GeneratedRegex(@"(?im)\bTotal:\s*(?<count>\d+)|^[#ℹ]\s*tests\s+(?<count>\d+)\s*$")]
    private static partial Regex TestTotal();

    [GeneratedRegex(@"(?im)^Exit code:\s*(?<code>-?\d+)\s*$")]
    private static partial Regex ExitCode();

    // Anchored to the start of a line (or the TAP comment, error or yaml field that starts one), so an assertion message that
    // merely quotes the phrase is still read as a test that ran.
    [GeneratedRegex(@"(?im)^\s*[#ℹ]?\s*(?:\S*Error\b[^\r\n]*?:\s*|error:\s*['""]?)?(?:ModuleNotFoundError|ImportError|ERR_MODULE_NOT_FOUND|Cannot find module|No tests? (?:found|ran|collected|is available))")]
    private static partial Regex NoExecution();

    [GeneratedRegex(@"(?i)(?:^|[/\\])\S+\.(?:[cm]?[jt]sx?|py|cs)(?::\d+)?$")]
    private static partial Regex BareTestFile();

    [GeneratedRegex(@"(?m)^\s*not ok \d+(?:\s*-\s*|\s+)(?<name>.+?)\s*$")]
    private static partial Regex TapFailures();

    /// <summary>
    /// Judges the output of a tests step's check against the files the step changed. The outcome is accepted only when the new
    /// tests ran and failed on the missing behaviour; any other outcome comes with the reason, as the feedback the model is given.
    /// </summary>
    internal static TestFirstDecision Evaluate(string? output, IReadOnlyList<string>? changedFiles)
    {
        string text = output ?? string.Empty;
        TestRunnerTotals runners = TestRunnerSummary.Read(text);
        int executed = ExecutedCount(text, runners);
        FailureFingerprint signature = PlanFailure.FailureSignature(FailureLinesNamed(text));
        int failing = FailingCount(signature, RunnerFailureNames(text, runners));
        TestFirstDecision Decision(string outcome, string feedback) => new(outcome, executed, failing, feedback);

        if (changedFiles is null) return Decision("unreadable", "the changed files could not be checked; report_blocker before continuing");
        if (changedFiles.Count == 0) return Decision("no-test-changes", "no test file was written or changed in this step: write the tests this step names");
        if (changedFiles.FirstOrDefault(path => !TestPaths.IsTestPath(path)) is { } implementation)
            return Decision("non-test-changed", $"a non-test file changed: {implementation}; restore it and write only tests");
        if (PlanFailure.BuildBroken(text) || signature.Items.Any(PlanFailure.IsBuildErrorCode))
            return Decision("build-error", "the check has a build or syntax error, not a failing behaviour test; fix the test setup or use report_blocker" + MissingModuleHint(changedFiles));
        if (CheckVacuity.NoTestsRan(text) || NoExecution().IsMatch(PlanFailure.WithoutTestFailureDetails(text)) ||TestTotal().IsMatch(text) && executed == 0 ||
            runners.Found && executed == 0 || runners.Problems.NoTestFiles)
            return Decision("no-test-ran", "no test ran: if the tests cannot import the code under test, say so with report_blocker" + MissingModuleHint(changedFiles));
        // A test file that failed to load beside the others is not a test that ran, so the step cannot be accepted on the others alone.
        if (runners.Problems.CollectionFailed)
            return Decision("build-error", "a test file could not be loaded, so its tests did not run; fix the test setup or use report_blocker" + MissingModuleHint(changedFiles));
        Match exit = ExitCode().Match(text);
        if (executed < 1 || !exit.Success || !int.TryParse(exit.Groups["code"].Value, out int code))
            return Decision("unreadable", "no test ran: if the tests cannot import the code under test, say so with report_blocker");
        if (code == 0)
            return Decision("tests-pass", "these tests already pass, so they do not describe new behaviour; test what this step must make true");
        if (failing < 1)
            return Decision("unreadable", "no test ran: if the tests cannot import the code under test, say so with report_blocker");
        return Decision("accepted", "The new tests ran and failed on the missing behaviour as required.");
    }

    // The tests a run executed: the tests its summaries count, less the skipped ones.
    private static int ExecutedCount(string text, TestRunnerTotals runners)
    {
        // Several test projects print one summary each: the tests they ran add up, so one project with no tests cannot hide another.
        int total = TestTotal().Matches(text).Sum(match => int.TryParse(match.Groups["count"].Value, out int count) ? count : 0);
        int skipped = Regex.Matches(text, @"(?im)\bSkipped:\s*(?<count>\d+)|^[#ℹ]\s*skipped\s+(?<count>\d+)\s*$")
            .Sum(match => int.TryParse(match.Groups["count"].Value, out int count) ? count : 0);
        // pytest, jest and vitest print their own summaries, which never hold a dotnet or node one, so these totals do not overlap.
        total += runners.Total;
        skipped += runners.Skipped;
        return Math.Max(0, total - skipped);
    }

    // A node file-level line ("not ok 1 - tests/a.test.js") names the file, not a test, so it never becomes a failing test name.
    private static string FailureLinesNamed(string text) =>
        TapFailures().Replace(text, match => BareTestFile().IsMatch(match.Groups["name"].Value) ? match.Value : "FAILED " + match.Groups["name"].Value);

    // jest and vitest name their failing tests in their own lines (a jest block per failure, a vitest FAIL line per test with its file),
    // and the signature reads the same test twice or reads a file-level line, so their names are counted from those lines instead.
    private static int FailingCount(FailureFingerprint signature, IReadOnlyList<string>? runnerFailures) =>
        runnerFailures is not null
            ? runnerFailures.Distinct(StringComparer.OrdinalIgnoreCase).Count()
            : signature.Items.Count(item => !PlanFailure.IsBuildErrorCode(item) && !BareTestFile().IsMatch(item));

    // The failing test names a jest or vitest run printed, or null when the output is not from one of them. A jest block whose header
    // is the suite failing to load, or the console block, is not a test.
    private static IReadOnlyList<string>? RunnerFailureNames(string text, TestRunnerTotals runners)
    {
        if (runners.Runner.Jest)
        {
            return [.. JestFailureBlock().Matches(text)
                .Select(match => match.Groups["name"].Value.Trim())
                .Where(name => name is not ("Test suite failed to run" or "Console"))];
        }

        // A vitest line for a file that failed to load has no test name after the file, so only "file > suite > test" lines count.
        return runners.Runner.Vitest
            ? VitestFailureLine().Matches(text).Select(match => match.Groups["name"].Value.Trim()).ToArray()
            : null;
    }

    [GeneratedRegex(@"(?m)^\s*●\s+(?<name>[^\r\n]+?)\s*$")]
    private static partial Regex JestFailureBlock();

    [GeneratedRegex(@"(?m)^\s*FAIL\s+(?<name>\S[^\r\n]*? > [^\r\n]*?)\s*$")]
    private static partial Regex VitestFailureLine();

    private static readonly HashSet<string> CodeExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".ts", ".tsx", ".js", ".jsx", ".mjs", ".py", ".go", ".rs", ".java", ".kt", ".rb", ".php", ".c", ".cpp", ".h"
    };

    /// <summary>Whether a path has the extension of a source code file.</summary>
    internal static bool IsCodeFile(string path) => CodeExtensions.Contains(Path.GetExtension(path));

    /// <summary>
    /// The problems with a plan's test-first layout, one message each: an unknown kind, a tests step with no files, a file that
    /// is not a test, no verify command, a tests step last in the plan, or a behaviour change with no earlier tests step.
    /// </summary>
    internal static IEnumerable<string> PlanProblems(IReadOnlyList<PlanStepInput> steps)
    {
        bool earlierTests = false;
        for (int index = 0; index < steps.Count; index++)
        {
            PlanStepInput step = steps[index];
            string label = $"Step {index + 1} ({step.Title})";
            if (!string.IsNullOrWhiteSpace(step.Kind) && step.Kind != "tests")
                yield return $"{label} has unknown kind '{step.Kind}': use tests or leave it empty.";
            if (step.Kind == "tests")
            {
                if (step.Files is not { Length: > 0 }) yield return $"{label} is a tests step with no files.";
                foreach (string path in step.Files ?? [])
                    if (!TestPaths.IsTestPath(path)) yield return $"{label}: {path} is not a test path.";
                if (string.IsNullOrWhiteSpace(step.Verify)) yield return $"{label} is a tests step with no verify command.";
                if (index == steps.Count - 1) yield return $"{label}: the last step must run the whole project's checks and cannot be a tests step.";
                earlierTests = true;
            }
            else if (!earlierTests && (step.Files ?? []).Any(path => !TestPaths.IsTestPath(path) && CodeExtensions.Contains(Path.GetExtension(path))) && !IsSkeleton(step))
                yield return $"{label} changes behaviour and needs an earlier tests step: add a step before it whose \"kind\" field is the string \"tests\", whose files are only test files, and whose verify command runs just those tests.";
        }
    }

    // A skeleton has no behaviour to test yet; its signatures must build before the tests can import them.
    private static bool IsSkeleton(PlanStepInput step) => IsSkeleton(step.Detail, step.Verify);

    /// <summary>
    /// Whether a plan step is a skeleton step by its shape: its text says "skeleton" and "not implemented", and its verify command
    /// is a build or syntax check.
    /// </summary>
    internal static bool IsSkeletonStep(PlanStep step) => IsSkeleton(step.Detail, step.Verify);

    // "not implemented" in any spelling (NotImplementedException, NotImplementedError, Error("not implemented")), and the Rust
    // macros that stand for a missing body.
    [GeneratedRegex(@"(?i)not ?implemented|\bunimplemented!\s*\(|\btodo!\s*\(")]
    private static partial Regex NotImplementedMarker();

    /// <summary>Whether a source file's text holds a body that throws or panics with "not implemented".</summary>
    internal static bool HasNotImplementedBody(string text) => NotImplementedMarker().IsMatch(text);

    private static bool IsSkeleton(string detail, string? verify) =>
        detail.Contains("skeleton", StringComparison.OrdinalIgnoreCase) &&
        detail.Contains("not implemented", StringComparison.OrdinalIgnoreCase) &&
        Regex.IsMatch(verify ?? string.Empty, @"^(?:dotnet build|(?:npx )?tsc --noEmit|(?:python|python3|py -3) -m py_compile\s+\S+|node --check\s+\S+\.(?:js|mjs|cjs))$", RegexOptions.IgnoreCase);

    /// <summary>
    /// True when an accepted tests step follows a skeleton step and most of its tests already pass. Against bodies that only throw
    /// "not implemented", nearly every test of the new behaviour should fail, so a mostly passing run says the skeleton step wrote
    /// the behaviour itself. The skeleton step itself is checked when it is accepted (see StepAcceptance.Skeleton): a skeleton
    /// whose bodies do not throw "not implemented" gets one more round. This is only a warning for the run log and does not
    /// refuse the tests step: it cannot change the skeleton, and a tests step may also cover behaviour that already exists.
    /// </summary>
    internal static bool SkeletonLooksImplemented(IReadOnlyList<PlanStep> steps, PlanStep testsStep, TestFirstDecision decision)
    {
        if (!decision.Accepted || decision.Failing * 2 >= decision.Executed) return false;
        PlanStep? before = steps.Where(step => step.Id < testsStep.Id && !PlanTestsSteps.IsTestsKind(step)).MaxBy(step => step.Id);
        return before is not null && IsSkeleton(before.Detail, before.Verify);
    }
}
