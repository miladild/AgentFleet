using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// A step's check can run code without type checking it (a test runner that strips types), so a worker can write a class the
/// compiler rejects and then chase the test failures that causes without seeing the real reason. When a step's check fails and
/// the project has a typecheck script, the script runs in the same workspace and the errors it prints for the files the step
/// lists go back to the worker with the failure. Errors in other files are left out: they usually belong to a later step.
/// </summary>
internal sealed partial class TypecheckAdvisor
{
    /// <summary>The run-log kind of the type errors sent back with a failed check.</summary>
    private const string TypecheckHintKind = "typecheck-hint";

    private const string TypecheckScriptCommand = "npm run typecheck";

    /// <summary>How many type error lines a failed check carries.</summary>
    private const int TypecheckLinesShown = 20;

    private readonly IPlanRunLog _store;
    private readonly PlanStepRunner _commands;
    private readonly ILogger _logger;
    // What type errors each step was last sent, so the same ones are not sent for ever.
    private readonly RepeatedHintLimiter _hints = new();

    /// <summary>
    /// The advisor of one runner. It writes the run log, runs the type checks through the tools and logs the ones it cannot run.
    /// It holds the repeated-hint memory, which lives as long as the runner and is not cleared at the end of a run.
    /// </summary>
    internal TypecheckAdvisor(IPlanRunLog store, PlanStepRunner commands, ILogger logger)
    {
        _store = store;
        _commands = commands;
        _logger = logger;
    }

    // A compiler error line as tsc prints it without colour: "src/a.ts(3,11): error TS2300: Duplicate identifier 'x'."
    [GeneratedRegex(@"^(?<path>[^\s(][^(]*)\(\d+,\d+\): error TS\d+:", RegexOptions.CultureInvariant)]
    private static partial Regex TypecheckErrorStart();

    /// <summary>Whether the package file declares a non-empty typecheck script.</summary>
    internal static bool HasTypecheckScript(string? packageJson)
    {
        if (string.IsNullOrWhiteSpace(packageJson))
        {
            return false;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(packageJson);
            return document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("scripts", out JsonElement scripts) && scripts.ValueKind == JsonValueKind.Object &&
                scripts.TryGetProperty("typecheck", out JsonElement script) && script.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(script.GetString());
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>The error lines whose file the predicate accepts, each with the indented lines that continue it.</summary>
    /// <param name="output">The compiler's output.</param>
    /// <param name="listed">Whether an error in the given file is wanted.</param>
    /// <param name="nodeTestRunner">Whether the project's tests run on the node test runner: only then is the compiler's advice to install test runner types replaced.</param>
    internal static IEnumerable<string> TypecheckErrorLines(string output, Func<string, bool> listed, bool nodeTestRunner = false)
    {
        bool keeping = false;
        foreach (string raw in output.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            Match start = TypecheckErrorStart().Match(line);
            if (start.Success)
            {
                keeping = listed(start.Groups["path"].Value.Replace('\\', '/'));
            }
            else if (!keeping || line.Length == 0 || !char.IsWhiteSpace(line[0]))
            {
                keeping = false;
                continue;
            }

            if (keeping)
            {
                yield return nodeTestRunner ? WithoutTestRunnerTypesAdvice(line) : line;
            }
        }
    }

    // The compiler's advice for an undefined test function: it asks to install type definitions for jest or mocha.
    [GeneratedRegex(@"\s*Do you need to install type definitions for a test runner\?.*$", RegexOptions.CultureInvariant)]
    private static partial Regex TestRunnerTypesAdvice();

    /// <summary>The text that replaces the compiler's advice to install test runner type definitions.</summary>
    internal const string NodeTestAdvice =
        " Import the test functions from node:test instead of installing a test framework or type definitions: " +
        "import { describe, it } from \"node:test\" and import assert from \"node:assert/strict\".";

    /// <summary>
    /// The error line with the compiler's advice to install test runner type definitions (jest or mocha types) replaced by the advice to
    /// import the test functions from node:test, which needs no installation. Any other line is returned as it is.
    /// </summary>
    internal static string WithoutTestRunnerTypesAdvice(string line) =>
        TestRunnerTypesAdvice().IsMatch(line) ? TestRunnerTypesAdvice().Replace(line, NodeTestAdvice) : line;

    /// <summary>
    /// What a type check says about a failed check, or null when the step's own check is a type check or there is nothing to say: the
    /// errors the project's typecheck script prints for the files the step lists, then the errors the compiler prints for the step's own
    /// test files, which the script may not read (see TypecheckAdvisor.TestFiles). Each part only adds evidence: a command that cannot
    /// run is logged and never fails or holds a step.
    /// </summary>
    internal async Task<string?> HintAsync(RepairRound round, string? checkOutput, CancellationToken cancellationToken)
    {
        PlanRecord plan = round.Site.Plan;
        PlanStep step = round.Site.Step;
        if (string.IsNullOrWhiteSpace(plan.WorkingDirectory) || (step.Verify ?? string.Empty).Contains("typecheck", StringComparison.OrdinalIgnoreCase) ||
            (step.Verify ?? string.Empty).Contains("tsc", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        StepEventScope scope = round.Scope;
        string? scriptHint = await ScriptHintAsync(plan, step, scope, cancellationToken);
        string? testFilesHint = await TestFilesHintAsync(new TypecheckRound(plan, step, scope, checkOutput, scriptHint), cancellationToken);
        string? hint = scriptHint is null ? testFilesHint : testFilesHint is null ? scriptHint : $"{scriptHint}\n\n{testFilesHint}";
        return LimitRepeatedHint(plan, step, scope, hint);
    }

    // "src/a.ts(28,11): error TS2300: Duplicate identifier 'history'."
    [GeneratedRegex(@"^(?<path>[^\s(][^(]*)\((?<line>\d+),\d+\): error TS2300: Duplicate identifier '(?<name>[^']+)'", RegexOptions.CultureInvariant)]
    private static partial Regex DuplicateIdentifier();

    /// <summary>
    /// What to do about a name used twice in one file: the error says where, and a small model that is only told where keeps
    /// editing around it. Measured in three runs: a class had a private field and a method with the same name, so a call of the
    /// method failed with "is not a function", the hint named both lines in nine rounds and the worker never renamed either.
    /// Empty when no name appears twice in a file.
    /// </summary>
    internal static string DuplicateMemberAdvice(IEnumerable<string> errorLines)
    {
        var advice = new List<string>();
        foreach (IGrouping<(string Path, string Name), int> group in errorLines
            .Select(line => DuplicateIdentifier().Match(line))
            .Where(match => match.Success)
            .GroupBy(match => (match.Groups["path"].Value, match.Groups["name"].Value), match => int.Parse(match.Groups["line"].Value, System.Globalization.CultureInfo.InvariantCulture)))
        {
            int[] lines = [.. group.Distinct().Order()];
            if (lines.Length < 2)
            {
                continue;
            }

            advice.Add($"`{group.Key.Name}`{DeclaredTwice}{group.Key.Path} (lines {string.Join(" and ", lines)}). A class cannot have a field and a " +
                       $"method with the same name, and the field hides the method, so a call such as `store.{group.Key.Name}()` fails with \"is not a function\". " +
                       $"Keep the name that the step text and the tests use for the public method, and rename the other one (for example the private field to `_{group.Key.Name}`) " +
                       "in every place it is used, including each `this." + group.Key.Name + "`. Finish the whole rename before you run a test: change the declaration " +
                       $"first, then use edit_file with replaceAll to change every `this.{group.Key.Name}.` to `this._{group.Key.Name}.` and every " +
                       $"`this.{group.Key.Name} =` to `this._{group.Key.Name} =`. The failing count can go up while the rename is half done; that is expected.");
        }

        return advice.Count == 0 ? string.Empty : "\n" + string.Join('\n', advice);
    }

    // The words of the advice about a name declared twice; the next round's edit check looks for them (see RenameDue).
    private const string DeclaredTwice = " is declared twice in ";

    /// <summary>
    /// Whether the last type-check hint sent for the step told the worker to rename a name that is declared twice.
    /// </summary>
    internal bool RenameDue(PlanRecord plan, PlanStep step) => _hints.LastHintContains(plan.Id, step.Id, DeclaredTwice);

    // The hint, or null when the same type errors already went out as often as RepeatedHintLimiter allows. A round with no hint
    // starts the count again. The run log says when a hint was left out.
    private string? LimitRepeatedHint(PlanRecord plan, PlanStep step, StepEventScope scope, string? hint)
    {
        if (hint is null)
        {
            _hints.Reset(plan.Id, step.Id);
            return null;
        }

        RepeatedHintLimiter.Decision decision = _hints.Consider(plan.Id, step.Id, hint);
        if (decision.Send)
        {
            return hint;
        }

        _store.AddEvent(scope.PlanId, scope.Event(TypecheckHintKind,
            $"The same type errors were already sent {decision.SentBefore} times in a row and did not change, so they are repeated, not sent again."));
        return null;
    }

    /// <summary>
    /// The type errors in the files the step lists, or null when the project has no typecheck script, the type check passes, or it
    /// prints nothing about those files.
    /// </summary>
    private async Task<string?> ScriptHintAsync(PlanRecord plan, PlanStep step, StepEventScope scope, CancellationToken cancellationToken)
    {
        try
        {
            string package = Path.Combine(plan.WorkingDirectory!, "package.json");
            if (!File.Exists(package) || !HasTypecheckScript(File.ReadAllText(package)))
            {
                return null;
            }

            string[] declared = [.. FleetPlanContext.DeclaredPaths(plan, step)];
            (bool passed, string output) = await _commands.RunRepairCommandAsync(plan, TypecheckScriptCommand, cancellationToken);
            if (passed)
            {
                return null;
            }

            string[] lines = [.. TypecheckErrorLines(output, path => NamesDeclared(plan, declared, path), TestRunnerKind.UsesNodeRunner(plan.WorkingDirectory, step.Verify)).Take(TypecheckLinesShown)];
            if (lines.Length == 0)
            {
                return null;
            }

            string errors = string.Join('\n', lines);
            string advice = DuplicateMemberAdvice(lines);
            _store.AddEvent(scope.PlanId, scope.Event(TypecheckHintKind,
                $"`{TypecheckScriptCommand}` reports errors in this step's files:\n{errors}{advice}"));
            return $"The project's type check (`{TypecheckScriptCommand}`) rejects this step's files. The test run does not type check, " +
                   $"so these errors may be the real reason the tests fail:\n{errors}{advice}";
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogWarning(exception, "Plan {PlanId} step {StepId}: the type check could not run, so the failed check goes back without it.", plan.Id, step.Id);
            return null;
        }
    }

    private static bool NamesDeclared(PlanRecord plan, string[] declared, string printedPath)
    {
        try
        {
            string full = Path.GetFullPath(Path.Combine(plan.WorkingDirectory!, printedPath));
            return declared.Any(path => FleetPlanContext.Names(path, full));
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
        {
            return false;
        }
    }
}
