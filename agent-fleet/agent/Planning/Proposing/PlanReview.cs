using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// Checks a proposed plan for the mistakes that make it fail in the night rather than in front of the user: a check
/// that is a sentence instead of a command, a check that needs a file only a later step creates, a project folder
/// that is not there. Measured with the model that writes the plan: one plan had "File src/slug.js should exist" as a check,
/// another checked step 1 with a test file step 3 writes. Either would have spent every attempt and blocked the plan.
/// The model gets the problems back and proposes again, as it does for a broken diagram.
/// </summary>
internal static partial class PlanReview
{
    /// <summary>Shell built-ins a check may start with. They are not programs on the PATH, so the program check must not look for them there.</summary>
    internal static readonly HashSet<string> BuiltIns = new(StringComparer.OrdinalIgnoreCase)
    {
        "cd", "echo", "test", "[", "type", "dir", "exit", "true", "false", "set", "if", "call", "pushd", "popd", "where", "findstr", "chdir", "set-location", "sl"
    };

    [GeneratedRegex(@"&&|\|\||;|\|")]
    internal static partial Regex CommandSeparators();

    [GeneratedRegex("\"[^\"]*\"|'[^']*'|\\S+")]
    internal static partial Regex Tokens();

    [GeneratedRegex(@"\.[A-Za-z0-9]{1,6}$")]
    private static partial Regex FileExtension();

    /// <summary>Lists every problem with a proposed plan's folder, final step, tests-first split, dependencies and checks, one message each.</summary>
    /// <param name="workingDirectory">The plan's project folder, as the plan gives it.</param>
    /// <param name="steps">The plan's steps.</param>
    /// <param name="programExists">Tells whether a program is on the PATH; the PATH is searched when null.</param>
    /// <param name="testFirst">Whether the plan must follow the tests-first split.</param>
    public static IReadOnlyList<string> Problems(string? workingDirectory, IReadOnlyList<PlanStepInput> steps, Func<string, bool>? programExists = null, TestFirstMode testFirst = TestFirstMode.Off)
    {
        programExists ??= program => QuickProcess.FindOnPath(program) is not null;
        var problems = new List<string>();
        if (ProjectFolderProblem(workingDirectory) is { } folderProblem)
        {
            problems.Add(folderProblem);
        }

        string? root = ProjectRoot(workingDirectory);
        if (FinalStepProblem(steps, root) is { } finalProblem)
        {
            problems.Add(finalProblem);
        }

        if (testFirst == TestFirstMode.On) problems.AddRange(TestFirst.PlanProblems(steps));
        problems.AddRange(PlanGraph.Problems(steps));
        for (int index = 0; index < steps.Count; index++)
        {
            problems.AddRange(CheckProblems(root, steps, index, programExists));
        }

        return problems;
    }

    // Without checks the runner can only take the model's word for it, all night. The last step is where the
    // whole result is proven (the tests, the build), so it always needs one. Null when the last step is sound.
    private static string? FinalStepProblem(IReadOnlyList<PlanStepInput> steps, string? root)
    {
        if (steps.All(step => string.IsNullOrWhiteSpace(step.Verify)))
        {
            return "No step has a check, so nothing would prove the work is right. Give each step a command that fails when it " +
                   "did not work (run its tests, build the project, or call the new code with node -e or python -c), and end " +
                   "with a step that runs the whole test suite.";
        }

        if (string.IsNullOrWhiteSpace(steps[^1].Verify))
        {
            return $"The last step ({steps[^1].Title}) has no check: it should prove the whole result, for example by running all the tests or the build.";
        }

        if (steps[^1].ParallelGroup is not null)
        {
            return $"The last step ({steps[^1].Title}) cannot be in a parallel group: final validation must run after all project edits finish.";
        }

        return HasFinalValidation(steps[^1].Verify!, root)
            ? null
            : $"The last step ({steps[^1].Title}) needs a whole-project build or test-suite command as its check. The runner executes this command after the step's edits and uses its output for bounded repair retries; a syntax check of one file is not enough.";
    }

    // The project folder as a full path, trimmed; null when the plan does not give one.
    private static string? ProjectRoot(string? workingDirectory) =>
        string.IsNullOrWhiteSpace(workingDirectory) || !Path.IsPathFullyQualified(workingDirectory.Trim()) ? null : workingDirectory.Trim();

    private static string? ProjectFolderProblem(string? workingDirectory)
    {
        if (string.IsNullOrWhiteSpace(workingDirectory))
        {
            return "workingDirectory is missing: give the project's full folder path on the hub.";
        }

        if (!Path.IsPathFullyQualified(workingDirectory.Trim()))
        {
            return $"workingDirectory \"{workingDirectory}\" is not a full path: give the project's full folder path on the hub.";
        }

        string root = workingDirectory.Trim();

        // A plan may create its project folder, but only inside one that exists.
        if (!Directory.Exists(root) && !Directory.Exists(Path.GetDirectoryName(root.TrimEnd('\\', '/')) ?? string.Empty))
        {
            return $"workingDirectory \"{root}\" does not exist on the hub, and neither does its parent folder.";
        }

        return null;
    }

    /// <summary>
    /// What is wrong with one step's check: not a command the machine can run, one that never finishes, a file it uses
    /// that nothing creates in time. Empty when the check is sound. The same rules decide a plan at proposal time and a
    /// healed check at run time.
    /// </summary>
    internal static IReadOnlyList<string> CheckProblems(string? root, IReadOnlyList<PlanStepInput> steps, int index, Func<string, bool>? programExists = null)
    {
        programExists ??= program => QuickProcess.FindOnPath(program) is not null;
        PlanStepInput step = steps[index];
        int number = index + 1;
        if (string.IsNullOrWhiteSpace(step.Verify))
        {
            return [$"Step {number} ({step.Title}) has no bounded check. Every unattended step needs a command that proves it worked."];
        }

        string verify = step.Verify.Trim();
        if (PlanRunnerToolPolicy.CommandRefusal(verify) is { } refusal)
        {
            return [$"Step {number} ({step.Title}): its check is not safe for unattended retries. {refusal}"];
        }

        string? firstProgram = FirstProgram(verify);
        if (firstProgram is null || !IsRunnable(firstProgram, root, programExists))
        {
            return [NotRunnableProblem(step, number, verify, firstProgram)];
        }

        if (NeverFinishes(verify, root) is { } endless)
        {
            return [EndlessProblem(step, number, verify, endless)];
        }

        if (root is null)
        {
            return [];
        }

        return MissingFileProblems(steps, index, root, verify);
    }

    private static string NotRunnableProblem(PlanStepInput step, int number, string verify, string? firstProgram)
    {
        string launcherHint = OperatingSystem.IsWindows() &&
            (string.Equals(firstProgram, "python", StringComparison.OrdinalIgnoreCase) || string.Equals(firstProgram, "python3", StringComparison.OrdinalIgnoreCase)) &&
            QuickProcess.FindOnPath("py") is not null
            ? " The Windows Python launcher is available as py; use a check such as py -3 --version if that matches the project."
            : string.Empty;
        return $"Step {number} ({step.Title}): its check \"{Clip(verify)}\" is not a command the selected machine can run" +
               (firstProgram is not null && LooksLikeProgram(firstProgram) ? $" ({firstProgram} is not installed on the selected machine)" : string.Empty) +
               ". The fleet runs the check exactly as written: give a command that fails when the step did not work, such as node --test test/x.test.js, npm test or dotnet test." + launcherHint;
    }

    private static string EndlessProblem(PlanStepInput step, int number, string verify, string endless) =>
        $"Step {number} ({step.Title}): its check \"{Clip(verify)}\" runs {endless}, which does not exit on its own, so the fleet " +
        "would stop it at its time limit and the step would fail every attempt. Check the step with something that finishes: its " +
        "tests, the build or the typecheck (a test can start the server, call it and stop it). A plan cannot leave a server " +
        "running; tell the user the command that starts it instead.";

    // The files a check uses that do not exist yet: one that a later step creates, or one that no step names.
    private static List<string> MissingFileProblems(IReadOnlyList<PlanStepInput> steps, int index, string root, string verify)
    {
        PlanStepInput step = steps[index];
        int number = index + 1;
        var found = new List<string>();
        foreach (string file in FilesIn(verify))
        {
            string full = Resolve(root, file);
            if (File.Exists(full) || Directory.Exists(full))
            {
                continue;
            }

            int creator = IndexOfStepNaming(steps, root, full);
            if (creator > index)
            {
                found.Add(
                    $"Step {number} ({step.Title}): its check uses {file}, which step {creator + 1} creates, so it cannot pass when step {number} is done. " +
                    "Write the code and its test in the same step, or check this step with something that exists by then.");
            }
            else if (creator < 0)
            {
                found.Add(
                    $"Step {number} ({step.Title}): its check uses {file}, which does not exist and no step names in its files. " +
                    "List it in the files of the step that creates it.");
            }
        }

        return found;
    }

    /// <summary>The arguments of a check command that look like files: a path with a slash, or a name with an extension. Flags, globs and URLs are not.</summary>
    /// <param name="command">The check command.</param>
    internal static IEnumerable<string> FilesIn(string command)
    {
        foreach (Match match in Tokens().Matches(command).Skip(1))
        {
            string token = match.Value.Trim('"', '\'');
            // Inline code ("require('./src/x')"), flags (-v, /c on Windows), globs, URLs and assignments are not files.
            if (token.StartsWith('-') || token.IndexOfAny(['*', '?', '(', ')', '\'', '"', '{', '}', '[', ']', '<', '>', '$', '`', ',', ';', ' ', '=']) >= 0 ||
                token.Contains("://", StringComparison.Ordinal) || (token.StartsWith('/') && token.Length <= 4 && token.IndexOf('/', 1) < 0) ||
                token is "&&" or "||" or "|")
            {
                continue;
            }

            if (token.Contains('/') || token.Contains('\\') || FileExtension().IsMatch(token))
            {
                yield return token;
            }
        }
    }

    private static int IndexOfStepNaming(IReadOnlyList<PlanStepInput> steps, string root, string full)
    {
        for (int index = 0; index < steps.Count; index++)
        {
            if ((steps[index].Files ?? []).Any(file => !string.IsNullOrWhiteSpace(file) &&
                    string.Equals(Resolve(root, file.Trim()), full, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)))
            {
                return index;
            }
        }

        return -1;
    }

    /// <summary>Turns a path a plan gives into a full path, relative paths being taken from the project folder; returns the path as given when it cannot be resolved.</summary>
    /// <param name="root">The project folder.</param>
    /// <param name="path">The path as the plan gives it.</param>
    internal static string Resolve(string root, string path)
    {
        try
        {
            return Path.GetFullPath(Path.IsPathFullyQualified(path) ? path : Path.Combine(root, path));
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path;
        }
    }

    private static string Clip(string text) => TextClip.Cut(text, 120);
}
