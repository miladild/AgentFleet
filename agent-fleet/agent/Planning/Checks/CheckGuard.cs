using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>What the guard decided about a proposed check. Kind is "syntax-only" or "validation" when it was accepted.</summary>
internal sealed record CheckVerdict(bool Accepted, string Reason, string Kind = "");

/// <summary>
/// The deterministic gate between a model's proposal for a broken check and the check a step actually has. A step's
/// check is what keeps the model's word from being taken for the work, so a proposal is applied only when it cannot be
/// a way to pass without the work: it must be a command the plan could have been saved with (PlanReview), it must not
/// be one that passes whatever happens, and it must not be weaker than the one it replaces. A rewrite is either
/// syntax only (the same programs and arguments in a form the shell accepts) or it still runs the project's tests or
/// build and keeps everything the original validated.
/// </summary>
internal static partial class CheckGuard
{
    /// <summary>The longest a proposed check may be, in characters.</summary>
    public const int MaxLength = 600;

    // Programs that say nothing about the project: they print, wait, or look at a folder.
    private static readonly HashSet<string> TrivialPrograms = new(StringComparer.OrdinalIgnoreCase)
    {
        "echo", "true", ":", "exit", "type", "dir", "ls", "cat", "rem", "pwd", "where", "which", "write-host", "write-output",
        "set", "cd", "chdir", "pushd", "popd", "sleep", "timeout", "start-sleep", "test", "[", "ver", "date", "hostname",
        "whoami", "get-date", "get-location", "get-childitem", "gci", "get-content", "sl", "set-location"
    };

    // Programs a healed check may name although the hub does not have them: the worker may, and these are what plans use.
    private static readonly HashSet<string> KnownPrograms = new(StringComparer.OrdinalIgnoreCase)
    {
        "npm", "npx", "pnpm", "yarn", "bun", "bunx", "node", "tsc", "dotnet", "pytest", "python", "python3", "py", "pip", "go", "cargo",
        "mvn", "mvnw", "gradle", "gradlew", "make", "jest", "vitest", "mocha", "php", "phpunit", "deno", "ruby", "bundle", "rake", "swift", "flutter"
    };

    private static readonly HashSet<string> Glue = new(StringComparer.OrdinalIgnoreCase)
    {
        "if", "then", "fi", "{", "}", "(", ")", "($?)", "$?", "($?", "$?)", "$lastexitcode", "($lastexitcode", "$lastexitcode)",
        "-eq", "-ne", "&", "call", "@"
    };

    private static readonly HashSet<string> VersionWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "-v", "--version", "-version", "version", "-h", "--help", "help", "/?"
    };

    // A failure swallowed on purpose: the check would pass whatever the command did.
    [GeneratedRegex(@"(?ix)
        (?:\|\||;)\s*\(?\s*(?:exit(?:\s+/b)?\s+0|true|\$true|echo|cmd\s+/c\s+exit\s+0)\b
        |\bexit(?:\s+/b)?\s+0\b|silentlycontinue|-erroraction\s+ignore|erroractionpreference|\$lastexitcode\s*=\s*0")]
    private static partial Regex SwallowsFailure();

    [GeneratedRegex(@"(?ix)^\s*(?:cmd(?:\.exe)?\s+(?:/[a-z]\s+)*/c|(?:powershell|pwsh)(?:\.exe)?\s+(?:-\w+\s+)*-(?:command|c))\s+(?<inner>.+)$", RegexOptions.Singleline)]
    private static partial Regex ShellWrapper();

    [GeneratedRegex(@"&&|\|\||;|\||\r?\n")]
    private static partial Regex Separators();

    /// <summary>
    /// Decides whether a proposed check replaces the step's current one. The verdict says whether the proposal is accepted,
    /// why, and what kind of rewrite it is.
    /// </summary>
    public static CheckVerdict Validate(PlanRecord plan, PlanStep step, string original, string? proposal, Func<string, bool>? programExists = null)
    {
        string? candidate = proposal?.Trim();
        if (string.IsNullOrWhiteSpace(candidate))
        {
            return Reject("The proposal is empty.");
        }

        if (ShapeRefusal(candidate, original) is { } shape)
        {
            return shape;
        }

        string? root = string.IsNullOrWhiteSpace(plan.WorkingDirectory) ? null : plan.WorkingDirectory.Trim();
        Func<string, bool> known = KnownProgramCheck(original, programExists);
        if (PlanRefusal(plan, step, candidate, root, known) is { } refusal)
        {
            return refusal;
        }

        return RewriteVerdict(original, candidate, root);
    }

    // The plan's rules, the failure-swallowing check and the command rules, in that order. Null when none of them refuses.
    private static CheckVerdict? PlanRefusal(PlanRecord plan, PlanStep step, string candidate, string? root, Func<string, bool> known)
    {
        // A shell wrapper (cmd /c "...", powershell -Command "...") is how a command gets past a shell's syntax, not what
        // runs: the rules read the command inside it.
        string inner = Unwrap(candidate);
        List<PlanStep> ordered = [.. plan.Steps];
        int index = ordered.FindIndex(candidateStep => candidateStep.Id == step.Id);
        if (index < 0)
        {
            return Reject("The step is not in the plan.");
        }

        if (PlanProblemsRefusal(ordered, step, inner, root, known) is { } problem)
        {
            return problem;
        }

        if (SwallowsFailure().IsMatch(candidate))
        {
            return Reject("It would pass whatever the command does (the failure is swallowed).");
        }

        List<string[]> proposed = Segments(candidate);

        // The plan's rules read a command as && between programs; `if ($?) { npm test }` hides npm test from them.
        string plain = string.Join(" && ", proposed.Select(words => string.Join(' ', words)));
        return CommandRefusal(plain, proposed, step.Id == ordered.Max(planStep => planStep.Id), root);
    }

    private static CheckVerdict RewriteVerdict(string original, string candidate, string? root)
    {
        List<string[]> proposed = Segments(candidate);
        List<string[]> before = Segments(original);
        if (Flatten(before).SequenceEqual(Flatten(proposed), StringComparer.Ordinal))
        {
            return new CheckVerdict(true, "Same programs and arguments, written so the shell accepts them.", "syntax-only");
        }

        if (RewriteRefusal(proposed, before, root) is { } rewrite)
        {
            return rewrite;
        }

        return new CheckVerdict(true, "Still runs the project's tests or build and keeps what the original validated.", "validation");
    }

    // A program counts as known when it is on the machine, named by the original check, or one a healed check may name.
    private static Func<string, bool> KnownProgramCheck(string original, Func<string, bool>? programExists)
    {
        Func<string, bool> exists = programExists ?? (program => QuickProcess.FindOnPath(program) is not null);
        IReadOnlySet<string> originalPrograms = ProgramsOf(original);
        return program => exists(program) || originalPrograms.Contains(Path.GetFileNameWithoutExtension(program)) ||
                          KnownPrograms.Contains(Path.GetFileNameWithoutExtension(program));
    }

    // What a proposed command must not be: one that never finishes, one that does nothing a check can prove, or a last step's check
    // that is not the whole project's build or tests. Null when none of those holds.
    private static CheckVerdict? CommandRefusal(string plain, List<string[]> proposed, bool isLastStep, string? root)
    {
        if (PlanReview.NeverFinishes(plain, root) is { } endless)
        {
            return Reject($"It runs {endless}, which does not exit on its own.");
        }

        if (!proposed.Any(Substantive))
        {
            return Reject("It only prints, waits or looks at a folder, so it would pass without the work.");
        }

        if (isLastStep && !PlanReview.HasFinalValidation(plain, root))
        {
            return Reject("It is the plan's last step: its check has to be a whole-project build or test-suite command that covers every gate the project defines.");
        }

        return null;
    }

    // The proposal's own shape: its size, one line, not the check the step already has, and the plan's command rules
    // (PlanRunnerToolPolicy). Null when all of those pass.
    private static CheckVerdict? ShapeRefusal(string candidate, string original)
    {
        if (candidate.Length > MaxLength)
        {
            return Reject($"The proposal is {candidate.Length} characters; a check is one short command (at most {MaxLength}).");
        }

        if (candidate.Contains('\n') || candidate.Contains('\r'))
        {
            return Reject("A check is one command on one line.");
        }

        if (string.Equals(Collapse(candidate), Collapse(original), StringComparison.OrdinalIgnoreCase))
        {
            return Reject("It is the check the step already has.");
        }

        if (PlanRunnerToolPolicy.CommandRefusal(candidate) is { } refusal)
        {
            return Reject(refusal);
        }

        return null;
    }

    // The plan's own rules over the whole step list, with this step's check replaced by the proposal. Null when there are none.
    private static CheckVerdict? PlanProblemsRefusal(List<PlanStep> ordered, PlanStep step, string inner, string? root, Func<string, bool> known)
    {
        List<PlanStepInput> inputs = ordered.Select(planStep => new PlanStepInput(
            planStep.Title, planStep.Detail, [.. planStep.Files], planStep.Id == step.Id ? inner : planStep.Verify,
            planStep.Tier, planStep.ParallelGroup)).ToList();
        int index = ordered.FindIndex(candidateStep => candidateStep.Id == step.Id);
        IReadOnlyList<string> problems = PlanReview.CheckProblems(root, inputs, index, known);
        if (problems.Count > 0)
        {
            return Reject(problems[0]);
        }

        return null;
    }

    // A rewrite that is not syntax only must still run the project's tests or build, add nothing that is not a test or a
    // build, and keep every validation the original ran. Null when all three hold.
    private static CheckVerdict? RewriteRefusal(List<string[]> proposed, List<string[]> before, string? root)
    {
        if (!proposed.Any(words => IsValidation(words)))
        {
            return Reject("It changes what the check runs, so it has to run the project's tests, typecheck or build.");
        }

        // The only new things a rewrite may add are the project's own tests and builds, and a change of folder: a model
        // reading output it did not write is not given a way to make the machine run anything else. That includes a
        // harmless-looking last command (`npm test; ls`, `npm test || dir`, `npm test | cat`): the exit code of a chain is the
        // last command's, so a trivial one at the end would make the check pass whatever the tests did.
        foreach (string[] added in proposed.Where(words => words[0] != "cd" && !IsValidation(words) &&
                     !before.Any(original => original.SequenceEqual(words, StringComparer.Ordinal))))
        {
            return Reject($"It adds `{string.Join(' ', added)}`, which the original check did not run and which is not a test or a build.");
        }

        foreach (string[] segment in before.Where(words => IsValidation(words) && !IsEndless(words, root)))
        {
            if (!proposed.Any(words => words.SequenceEqual(segment, StringComparer.Ordinal) || Covers(words, segment, root)))
            {
                return Reject($"It drops `{string.Join(' ', segment)}`, which the original check ran.");
            }
        }

        return null;
    }

    private static CheckVerdict Reject(string reason) => new(false, reason);
}
