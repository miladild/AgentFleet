using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// A project's type check can leave a step's own test files out (a tsconfig.json whose "include" lists only the source folder), and the
/// test run strips types, so a test that hands a constructor the wrong kind of value does not fail there. Measured on a real run: the
/// service under test caught the call error inside its own try block, the test died later on a missing property, and the worker spent
/// fifteen rounds looking at the wrong code. When a step's check fails with a TypeError or a ReferenceError, the step's own TypeScript
/// test files are type-checked with the compiler options of the project's tsconfig.json (see TypecheckFlags), and the errors that name
/// those files go back with the failure, as the typecheck script's errors do (see TypecheckAdvisor).
/// </summary>
internal sealed partial class TypecheckAdvisor
{
    // The compiler is the project's own copy, run directly: no package manager, no script, and nothing written (a check never emits).
    private const string TypecheckCompilerCommand = "node node_modules/typescript/bin/tsc --noEmit --incremental false";

    /// <summary>How many of the step's test files one compiler run names.</summary>
    private const int TypecheckTestFilesMax = 5;

    private static readonly string[] TypeScriptFileEndings = [".ts", ".tsx", ".mts", ".cts"];

    // A failed check of one step round, with what the test-file check needs of it: the plan and step, the round's run-log scope, the
    // check's output, and the hint the typecheck script gave (null when it gave none).
    private sealed record TypecheckRound(PlanRecord Plan, PlanStep Step, StepEventScope Scope, string? CheckOutput, string? ScriptHint);

    // The test files of one check: the step's own, the ones the failing check names, and the ones the compiler is given.
    private sealed record TestFileSet(
        (string Full, string Relative)[] Own,
        (string Full, string Relative)[] Named,
        (string Full, string Relative)[] Tests);

    // A runtime error a type check could explain: a value of the wrong kind, or a name that is not there. Whole words, as printed.
    [GeneratedRegex(@"\b(?:TypeError|ReferenceError)\b", RegexOptions.CultureInvariant)]
    private static partial Regex TypecheckRuntimeError();

    // A path that is safe to put on a command line: letters, digits and "_ . / @ -", and not starting with "-" or "@", which the compiler
    // would read as an option or as a file of arguments. \z and not $, because $ also matches before a final newline.
    [GeneratedRegex(@"\A[A-Za-z0-9_.][A-Za-z0-9_./@-]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex TypecheckPlainPath();

    /// <summary>
    /// The type errors in the step's own TypeScript test files as the compiler reports them with the project's own options, or null when
    /// the check does not apply: the failure is not a TypeError or a ReferenceError, the project has no tsconfig.json whose options can be
    /// reproduced, the step lists no existing TypeScript test file, or the compiler passes, cannot run or prints nothing about them. Only
    /// errors in those files are kept: the errors in the step's other files are the typecheck script's to report. It only adds evidence:
    /// a command that cannot run is logged and never fails or holds a step. The caller has already left out a step whose own check is a
    /// type check (see HintAsync). A test file whose errors the typecheck script's hint already names is not checked again: the script reads
    /// it, so its errors are not sent twice.
    /// </summary>
    private async Task<string?> TestFilesHintAsync(TypecheckRound round, CancellationToken cancellationToken)
    {
        string? checkOutput = round.CheckOutput;
        if (string.IsNullOrEmpty(checkOutput))
        {
            return null;
        }

        try
        {
            string? options = ProjectCompilerOptions(round.Plan);
            if (options is null)
            {
                return null;
            }

            TestFileSet files = SelectTestFiles(round.Plan, round.Step, checkOutput, round.ScriptHint);
            if (files.Tests.Length == 0)
            {
                return null;
            }

            return await CompileTestFilesAsync(round, files, options, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogWarning(exception, "Plan {PlanId} step {StepId}: the type check of the test files could not run, so the failed check goes back without it.", round.Plan.Id, round.Step.Id);
            return null;
        }
    }

    // Runs the compiler on the test files and returns the report for the failed check, or null when it passes or names no error in them.
    private async Task<string?> CompileTestFilesAsync(TypecheckRound round, TestFileSet files, string options, CancellationToken cancellationToken)
    {
        (bool passed, string output) = await _commands.RunRepairCommandAsync(round.Plan, CompilerCommand(options, files.Tests), cancellationToken);
        if (passed)
        {
            return null;
        }

        // Only the test files: the step's other files are covered by the typecheck script's errors.
        string[] lines = TestFileErrorLines(round.Plan, files.Tests, output, TestRunnerKind.UsesNodeRunner(round.Plan.WorkingDirectory, round.Step.Verify));
        return lines.Length == 0 ? null : ReportTestFileErrors(round, files, string.Join('\n', lines));
    }

    // The compiler options of the project's tsconfig.json, or null when there is no such file or its options cannot be reproduced.
    private static string? ProjectCompilerOptions(PlanRecord plan)
    {
        string tsconfig = Path.Combine(plan.WorkingDirectory!, "tsconfig.json");
        return File.Exists(tsconfig) ? TypecheckFlags.FromTsconfig(File.ReadAllText(tsconfig)) : null;
    }

    private static TestFileSet SelectTestFiles(PlanRecord plan, PlanStep step, string checkOutput, string? scriptHint)
    {
        // The step's own test files are checked for a TypeError or a ReferenceError; a test file the step does not list but the failing
        // check names is checked for any failure: it existed before the step, so a call in it that no longer matches the code is a type error
        // whatever it fails with (measured: an assertion on a 503, ten rounds of reading the wrong code).
        (string Full, string Relative)[] own = TypecheckRuntimeError().IsMatch(checkOutput) ? TypecheckTestFiles(plan, step) : [];
        (string Full, string Relative)[] named = NamedTestFiles(plan, step, checkOutput);
        (string Full, string Relative)[] tests = [.. own.Concat(named)
            .Where(file => scriptHint is null || !scriptHint.Contains(file.Relative, StringComparison.Ordinal))
            .DistinctBy(file => file.Relative, StringComparer.OrdinalIgnoreCase)
            .Take(TypecheckTestFilesMax)];
        return new TestFileSet(own, named, tests);
    }

    // The compiler command line: the project's options, then the test files by their relative paths.
    private static string CompilerCommand(string compilerOptions, (string Full, string Relative)[] tests)
    {
        string options = compilerOptions.Length == 0 ? string.Empty : compilerOptions + " ";
        return $"{TypecheckCompilerCommand} {options}{string.Join(' ', tests.Select(file => file.Relative))}";
    }

    private static string[] TestFileErrorLines(PlanRecord plan, (string Full, string Relative)[] tests, string output, bool nodeTestRunner)
    {
        string[] checkedFiles = [.. tests.Select(file => file.Full)];
        return [.. TypecheckErrorLines(output, path => NamesDeclared(plan, checkedFiles, path), nodeTestRunner).Take(TypecheckLinesShown)];
    }

    // Logs the compiler's errors for the test files, and returns the text that goes back to the worker with the failed check.
    private string ReportTestFileErrors(TypecheckRound round, TestFileSet files, string errors)
    {
        bool onlyNamed = files.Tests.All(test => files.Named.Any(file => file.Relative.Equals(test.Relative, StringComparison.OrdinalIgnoreCase)) &&
                                                 !files.Own.Any(file => file.Relative.Equals(test.Relative, StringComparison.OrdinalIgnoreCase)));
        _store.AddEvent(round.Scope.PlanId, round.Scope.Event(TypecheckHintKind,
            (onlyNamed
                ? "The failing check names test files this step does not list; type-checked with the project's own compiler options, they report errors:"
                : "The step's test files, type-checked with the project's own compiler options, report errors:") + $"\n{errors}"));
        return onlyNamed
            ? "The failing check names test files that this step does not list and that already existed. The test run does not type check. " +
              "The compiler, run on them with the project's own options, reports these errors: the code they call no longer matches them, " +
              $"because this step or an earlier one changed it. Fix the code, not the test, unless the step's text says to change the test:\n{errors}"
            : "The test run does not type check. The compiler, run on this step's test files with the project's own options, " +
              $"reports these errors, which may be the real reason the tests fail:\n{errors}";
    }

    // A TypeScript file path as a test runner prints it in a failure: relative ("test\app.test.ts:30:12") or absolute ("F:\p\test\app.test.ts:30:12").
    [GeneratedRegex(@"(?:[A-Za-z]:)?[^\s:()'""<>|*?]+\.(?:ts|tsx|mts|cts)(?=:\d|\)|\s|$)", RegexOptions.CultureInvariant)]
    private static partial Regex PrintedTypeScriptPath();

    // The test files the failed check names that the step does not list, that exist in the project and can be named on a command line.
    private static (string Full, string Relative)[] NamedTestFiles(PlanRecord plan, PlanStep step, string checkOutput)
    {
        string root = Path.GetFullPath(plan.WorkingDirectory!);
        string[] declared = [.. FleetPlanContext.DeclaredPaths(plan, step)];
        var found = new List<(string Full, string Relative)>();
        foreach (Match match in PrintedTypeScriptPath().Matches(checkOutput))
        {
            string full;
            try
            {
                full = Path.GetFullPath(Path.Combine(root, match.Value.Replace('\\', '/')));
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
            {
                continue;
            }

            if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !File.Exists(full))
            {
                continue;
            }

            string relative = Path.GetRelativePath(root, full).Replace('\\', '/');
            if (TestPaths.IsTestPath(relative) && TypecheckPlainPath().IsMatch(relative) && !UnlistedFileRules.IsFleetOrDependencyPath(relative) &&
                !declared.Any(path => FleetPlanContext.Names(path, full)))
            {
                found.Add((full, relative));
            }
        }

        return [.. found.DistinctBy(file => file.Relative, StringComparer.OrdinalIgnoreCase).Take(TypecheckTestFilesMax)];
    }

    // The test files the step lists that exist and can be named on a command line, with their paths relative to the project and written
    // with forward slashes. Existence is read on the hub's copy; for a step that runs on a worker the files of the attempt were synced to
    // the hub before the check ran, so a test file written in this very round is there.
    private static (string Full, string Relative)[] TypecheckTestFiles(PlanRecord plan, PlanStep step)
    {
        string root = Path.GetFullPath(plan.WorkingDirectory!);
        return [.. FleetPlanContext.DeclaredPaths(plan, step)
            .Where(File.Exists)
            .Select(full => (Full: full, Relative: Path.GetRelativePath(root, full).Replace('\\', '/')))
            .Where(file => TypeScriptFileEndings.Any(ending => file.Relative.EndsWith(ending, StringComparison.Ordinal)) &&
                           TestPaths.IsTestPath(file.Relative) && TypecheckPlainPath().IsMatch(file.Relative))
            .DistinctBy(file => file.Relative, StringComparer.OrdinalIgnoreCase)
            .Take(TypecheckTestFilesMax)];
    }
}
