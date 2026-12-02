using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// Reads the commands a check is made of: the words of each command, the program it starts, and whether one command covers another.
/// </summary>
internal static partial class CheckGuard
{
    /// <summary>A command in the check's own words, shell glue removed: what the shell is asked to run, not how it is spelled.</summary>
    internal static List<string[]> Segments(string command)
    {
        var segments = new List<string[]>();
        foreach (string part in Separators().Split(Unwrap(command)))
        {
            List<string> words = WordsOf(part);
            // `exit $LASTEXITCODE` (its variable is glue) only hands the exit code on.
            if (words.Count == 0 || words is ["exit"])
            {
                continue;
            }

            DropCdDriveFlag(words);
            segments.Add([.. words]);
        }

        return segments;
    }

    private static List<string> WordsOf(string part)
    {
        List<string> words = [];
        foreach (Match match in PlanReview.Tokens().Matches(part))
        {
            string word = Clean(match.Value);
            if (word.Length > 0 && !IsGlue(words, word))
            {
                words.Add(words.Count == 0 ? ProgramName(word.ToLowerInvariant()) : word);
            }
        }

        return words;
    }

    // A `-eq 0` or `-ne 0` after a word is the shell's comparison of an exit code, not a word of the command.
    private static bool IsGlue(List<string> words, string word)
    {
        string lower = word.ToLowerInvariant();
        bool exitCodeTest = words.Count > 0 && words[^1] is "-eq" or "-ne" && lower is "0" or "0)";
        return exitCodeTest || Glue.Contains(word);
    }

    // cd /d folder is cd folder.
    private static void DropCdDriveFlag(List<string> words)
    {
        if (words[0] == "cd" && words.Count > 1 && words[1].Equals("/d", StringComparison.OrdinalIgnoreCase))
        {
            words.RemoveAt(1);
        }
    }

    private static string Unwrap(string command)
    {
        string text = command.Trim();
        for (int depth = 0; depth < 2; depth++)
        {
            Match wrapper = ShellWrapper().Match(text);
            if (!wrapper.Success)
            {
                break;
            }

            text = wrapper.Groups["inner"].Value.Trim();
            if (text.Length >= 2 && (text[0] == '"' || text[0] == '\'') && text[^1] == text[0])
            {
                text = text[1..^1];
            }
        }

        return text;
    }

    // Quotes and escapes are the shells' business, and slashes the same on both; everything else is kept as written.
    private static string Clean(string token)
    {
        string word = token.Trim().Replace("\"", string.Empty).Replace("'", string.Empty).Replace("`", string.Empty).Replace('\\', '/');
        return word.StartsWith("./", StringComparison.Ordinal) ? word[2..] : word;
    }

    private static string ProgramName(string lower) => lower switch
    {
        "chdir" or "set-location" or "sl" or "pushd" => "cd",
        _ => Path.GetFileNameWithoutExtension(lower).Length > 0 ? Path.GetFileNameWithoutExtension(lower) : lower
    };

    private static IEnumerable<string> Flatten(IEnumerable<string[]> segments) => segments.SelectMany(words => words);

    private static string Collapse(string text) => Regex.Replace(text.Trim(), @"\s+", " ");

    /// <summary>The programs a check starts, each once, compared without case.</summary>
    internal static IReadOnlySet<string> ProgramsOf(string command) =>
        Segments(command).Select(words => words[0]).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static bool Substantive(string[] words)
    {
        if (TrivialPrograms.Contains(words[0]))
        {
            return false;
        }

        return !(words.Length >= 2 && words.Skip(1).All(word => VersionWords.Contains(word)));
    }

    /// <summary>A command that runs the project's own tests, typecheck or build (not a linter, not a script of unknown purpose).</summary>
    internal static bool IsValidation(string[] words)
    {
        if (words.Length == 0)
        {
            return false;
        }

        string program = words[0];
        string? second = words.ElementAtOrDefault(1)?.ToLowerInvariant();
        switch (program)
        {
            case "npm" or "pnpm" or "yarn" or "bun":
                return IsPackageScriptValidation(words, second);
            case "npx" or "bunx" or "pnpx":
                return IsValidationTool(words);
            case "node":
                return words.Skip(1).Any(word => word is "--test" or "--check");
            case "tsc":
                return !words.Contains("-w") && !words.Contains("--watch");
            case "dotnet":
                return second is "test" or "build";
            case "pytest" or "phpunit" or "jest" or "vitest" or "mocha" or "ava":
                return true;
            case "python" or "python3" or "py":
                return IsPythonModuleValidation(words);
            case "go":
                return second is "test" or "build" or "vet";
            case "cargo":
                return second is "test" or "build" or "check";
            case "mvn" or "mvnw":
                return words.Skip(1).Any(word => word is "test" or "verify" or "package" or "compile");
            case "gradle" or "gradlew":
                return words.Skip(1).Any(word => word is "test" or "build" or "check");
            case "make" or "rake" or "deno" or "swift" or "flutter":
                return second is "test" or "build" or "check";
            default:
                return false;
        }
    }

    // `npm test`, `npm run build` and the like: the script's name is the word after `run`, or the word itself.
    private static bool IsPackageScriptValidation(string[] words, string? second)
    {
        string? script = second is "run" or "run-script" ? words.ElementAtOrDefault(2)?.ToLowerInvariant() : second;
        return script is not null && ValidationScript(script);
    }

    private static bool IsValidationTool(string[] words)
    {
        string? tool = words.Skip(1).FirstOrDefault(word => !word.StartsWith('-'))?.ToLowerInvariant();
        return tool is "jest" or "vitest" or "mocha" or "ava" or "tsc" or "tap" or "playwright" or "cypress";
    }

    private static bool IsPythonModuleValidation(string[] words)
    {
        int module = Array.IndexOf(words, "-m");
        return module >= 0 && words.ElementAtOrDefault(module + 1) is "pytest" or "unittest" or "mypy" or "compileall";
    }

    private static bool ValidationScript(string script) =>
        script.StartsWith("test", StringComparison.Ordinal) || script.StartsWith("build", StringComparison.Ordinal) ||
        script.StartsWith("typecheck", StringComparison.Ordinal) || script.StartsWith("type-check", StringComparison.Ordinal) ||
        script.StartsWith("check", StringComparison.Ordinal) || script.StartsWith("verify", StringComparison.Ordinal) ||
        script.StartsWith("compile", StringComparison.Ordinal) || script == "ci";

    private static bool IsEndless(string[] words, string? root) =>
        PlanReview.NeverFinishes(string.Join(' ', words), root) is not null;

    // A whole-project run of the same tool contains a narrower run of it (`node --test` runs what `node --test one.test.js`
    // ran), and so does the same run with more arguments, as long as it is still a whole-project run (`dotnet test
    // --blame-hang-timeout 60s` is, `dotnet test --filter X` is not).
    private static bool Covers(string[] wider, string[] narrower, string? root)
    {
        if (!PlanReview.IsWholeProjectValidation(string.Join(' ', wider), root))
        {
            return false;
        }

        bool sameTool = wider[0] == narrower[0] &&
            string.Equals(wider.ElementAtOrDefault(1), narrower.ElementAtOrDefault(1), StringComparison.OrdinalIgnoreCase);
        bool extendsIt = wider.Length >= narrower.Length && wider.Take(narrower.Length).SequenceEqual(narrower, StringComparer.Ordinal);
        return sameTool && (extendsIt || !PlanReview.IsWholeProjectValidation(string.Join(' ', narrower), root));
    }
}
