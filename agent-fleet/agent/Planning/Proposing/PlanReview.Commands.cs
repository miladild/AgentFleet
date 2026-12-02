namespace AgentFleet;

/// <summary>
/// Reads what a check's command does: whether it runs the whole project's build or tests, whether it keeps running instead of
/// finishing, and which program it starts. Npm-style scripts are looked up in the project's package.json.
/// </summary>
internal static partial class PlanReview
{
    // npm scripts that by convention start something that keeps running.
    private static readonly HashSet<string> ServerScripts = new(StringComparer.OrdinalIgnoreCase) { "dev", "start", "serve", "watch", "preview" };

    /// <summary>Whether a check command runs the whole project's build, tests or typecheck, rather than a part of it.</summary>
    /// <param name="command">The check command.</param>
    /// <param name="root">The project folder, which holds the package.json that npm-style scripts are read from; null when there is none.</param>
    /// <param name="depth">How many script levels have been followed; a script that names another script is followed at most twice.</param>
    internal static bool IsWholeProjectValidation(string command, string? root, int depth = 0)
    {
        if (depth > 2) return false;
        foreach (string segment in CommandSeparators().Split(command))
        {
            string[] words = WordsOf(segment);
            if (words.Length == 0) continue;
            string program = Path.GetFileNameWithoutExtension(words[0]).ToLowerInvariant();
            string? subcommand = words.ElementAtOrDefault(1)?.ToLowerInvariant();
            string? script = subcommand is "run" or "run-script" ? words.ElementAtOrDefault(2)?.ToLowerInvariant() : subcommand;

            if (program is "npm" or "pnpm" or "yarn" or "bun")
            {
                bool scriptCommand = subcommand is "run" or "run-script";
                if ((script is "test" or "build" or "typecheck") && words.Length <= (scriptCommand ? 3 : 2)) return true;
                if (scriptCommand && script is not null && words.Length == 3 &&
                    ScriptBody(root, script) is { } body && IsWholeProjectValidation(body, root, depth + 1)) return true;
            }

            if (program == "dotnet" && (subcommand is "build" or "test") && !words.Contains("--filter", StringComparer.OrdinalIgnoreCase)) return true;
            if (program == "cargo" && (subcommand is "build" or "test") &&
                !words.Any(word => word is "-p" or "--package" or "--test" or "--bench")) return true;
            if (program == "go" && (subcommand is "build" or "test") && words.Contains("./...", StringComparer.Ordinal) && !words.Contains("-run", StringComparer.OrdinalIgnoreCase)) return true;
            if (program == "mvn" && (subcommand is "test" or "verify" or "package")) return true;
            if ((program is "gradle" or "gradlew") && (subcommand is "test" or "build" or "check")) return true;
            if (program == "make" && (subcommand is "test" or "build" or "check") && words.Length == 2) return true;
            if ((program is "pytest" or "phpunit") && words.Length == 1) return true;
            if ((program is "python" or "python3" or "py") && subcommand == "-m" &&
                (words.ElementAtOrDefault(2) is "pytest" or "unittest") && words.Length == 3) return true;
            if (program == "node" && subcommand == "--test" &&
                !words.Skip(2).Any(word => (word is "--test-name-pattern" or "--test-only") ||
                    !word.StartsWith("-", StringComparison.Ordinal) &&
                    (word.Contains(".test.", StringComparison.OrdinalIgnoreCase) || word.Contains(".spec.", StringComparison.OrdinalIgnoreCase) ||
                     word.Contains('*') || word.Contains('/') || word.Contains('\\') || Path.HasExtension(word)))) return true;
            if (program == "tsc" && words.Contains("--noEmit", StringComparer.OrdinalIgnoreCase) &&
                !words.Skip(1).Any(word => Path.HasExtension(word))) return true;
        }

        return false;
    }

    /// <summary>
    /// Whether a final step's command runs every gate the project defines (build, test and typecheck scripts), not only some of them.
    /// A unit test alone must not replace a build in a web app, so each defined gate has to appear in the command.
    /// </summary>
    /// <param name="command">The final step's check command.</param>
    /// <param name="root">The project folder, or null when there is none.</param>
    internal static bool HasFinalValidation(string command, string? root)
    {
        if (!IsWholeProjectValidation(command, root)) return false;
        if (root is null) return true;

        // If package.json defines a build or test script, require every defined gate in the final command.
        // A unit test alone must not silently replace a production build in a web app.
        try
        {
            string packagePath = Path.Combine(root, "package.json");
            if (!File.Exists(packagePath)) return true;
            using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(packagePath));
            if (!document.RootElement.TryGetProperty("scripts", out System.Text.Json.JsonElement scripts) ||
                scripts.ValueKind != System.Text.Json.JsonValueKind.Object) return true;
            bool hasBuild = scripts.TryGetProperty("build", out _);
            bool hasTests = scripts.TryGetProperty("test", out _);
            bool hasTypecheck = scripts.TryGetProperty("typecheck", out _);
            return (!hasBuild || HasPackageScript(command, "build", root)) &&
                   (!hasTests || HasPackageScript(command, "test", root)) &&
                   (!hasTypecheck || HasPackageScript(command, "typecheck", root));
        }
        catch (Exception exception) when (FileErrors.IsExpectedOrJson(exception))
        {
            return false;
        }
    }

    private static bool HasPackageScript(string command, string requestedScript, string root, int depth = 0)
    {
        if (depth > 2) return false;
        foreach (string segment in CommandSeparators().Split(command))
        {
            string[] words = WordsOf(segment);
            if (words.Length == 0) continue;
            string program = Path.GetFileNameWithoutExtension(words[0]).ToLowerInvariant();
            if (program is not ("npm" or "pnpm" or "yarn" or "bun")) continue;
            string? subcommand = words.ElementAtOrDefault(1)?.ToLowerInvariant();
            string? script = subcommand is "run" or "run-script" ? words.ElementAtOrDefault(2)?.ToLowerInvariant() : subcommand;
            if (string.Equals(script, requestedScript, StringComparison.OrdinalIgnoreCase)) return true;
            if ((subcommand is "run" or "run-script") && script is not null && words.Length == 3 &&
                ScriptBody(root, script) is { } body && HasPackageScript(body, requestedScript, root, depth + 1)) return true;
        }

        return false;
    }

    /// <summary>
    /// What in a check keeps running instead of finishing (a dev server, a watcher), or null. An npm, yarn, pnpm or bun
    /// script is looked up in the project's package.json. Measured: the model that writes the plan checked "Start the development server" with
    /// `npm run dev` (tsx watch), which can never pass.
    /// </summary>
    public static string? NeverFinishes(string command, string? root) => NeverFinishes(command, root, depth: 0);

    private static string? NeverFinishes(string command, string? root, int depth)
    {
        foreach (string segment in CommandSeparators().Split(command))
        {
            List<string> words = WordsOf(segment).ToList();
            if (words.Count > 0 && words[0].ToLowerInvariant() is "npx" or "bunx")
            {
                words.RemoveAt(0);
            }

            if (words.Count == 0)
            {
                continue;
            }

            if (words.Any(word => word.Equals("--watch", StringComparison.OrdinalIgnoreCase) || word.Equals("--watchAll", StringComparison.OrdinalIgnoreCase)))
            {
                return "a watcher (--watch)";
            }

            string? reason = ProgramNeverFinishes(words, root, depth);
            if (reason is not null)
            {
                return reason;
            }
        }

        return null;
    }

    // The reason the segment's program keeps running (a server, a watcher, an npm-style script that does), or null.
    private static string? ProgramNeverFinishes(List<string> words, string? root, int depth)
    {
        string program = Path.GetFileNameWithoutExtension(words[0]).ToLowerInvariant();
        string? second = words.Count > 1 ? words[1].ToLowerInvariant() : null;
        switch (program)
        {
            case "npm" or "yarn" or "pnpm" or "bun":
                return PackageScriptNeverFinishes(words, second, root, depth);
            case "nodemon" or "live-server" or "http-server" or "webpack-dev-server" or "ts-node-dev" or "serve" or "uvicorn" or "gunicorn":
                return $"{program}, a server or a watcher";
            case "next" when second is "dev" or "start":
            case "vite" when second is null or "dev" or "serve" or "preview":
            case "webpack" or "ng" when second == "serve":
            case "tsx" when second == "watch":
            case "dotnet" when second == "watch":
            case "flask" when second == "run":
            case "rails" when second is "s" or "server":
                return $"{program}{(second is null ? string.Empty : " " + second)}, a server or a watcher";
            case "tsc" when words.Contains("-w"):
                return "a watcher (tsc -w)";
            case "php" when words.Contains("serve", StringComparer.OrdinalIgnoreCase):
            case "python" or "python3" or "py" when words.Contains("http.server", StringComparer.OrdinalIgnoreCase):
                return "a web server";
            default:
                return null;
        }
    }

    // The reason an npm-style script keeps running: it is a server script, or its body does. The body is read one level down only.
    private static string? PackageScriptNeverFinishes(List<string> words, string? second, string? root, int depth)
    {
        string? script = second is "run" or "run-script" ? words.ElementAtOrDefault(2) : second;
        if (script is null)
        {
            return null;
        }

        if (ServerScripts.Contains(script))
        {
            return $"the \"{script}\" script, which by convention starts a server or a watcher";
        }

        if (depth == 0 && ScriptBody(root, script) is { } body && NeverFinishes(body, root, depth + 1) is { } inside)
        {
            return $"the \"{script}\" script ({inside})";
        }

        return null;
    }

    /// <summary>The command an npm-style script runs, read from the project's package.json; null when the file, the script or its command is missing.</summary>
    /// <param name="root">The project folder, or null when there is none.</param>
    /// <param name="script">The script's name.</param>
    internal static string? ScriptBody(string? root, string script)
    {
        try
        {
            string path = Path.Combine(root ?? string.Empty, "package.json");
            if (root is null || !File.Exists(path))
            {
                return null;
            }

            using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
            return document.RootElement.TryGetProperty("scripts", out var scripts) &&
                   scripts.ValueKind == System.Text.Json.JsonValueKind.Object &&
                   scripts.TryGetProperty(script, out var body) &&
                   body.ValueKind == System.Text.Json.JsonValueKind.String
                ? body.GetString()
                : null;
        }
        catch (Exception exception) when (FileErrors.IsExpectedOrJson(exception))
        {
            return null;
        }
    }

    private static bool IsDirectoryChange(string word) =>
        word.ToLowerInvariant() is "cd" or "pushd" or "chdir" or "set-location" or "sl";

    /// <summary>The program a check starts with, skipping any leading change of folder; null when the command names none.</summary>
    /// <param name="command">The check command.</param>
    internal static string? FirstProgram(string command)
    {
        foreach (string segment in CommandSeparators().Split(command))
        {
            string? first = FirstWordOf(segment);
            if (first is null || IsDirectoryChange(first))
            {
                continue;
            }

            return first;
        }

        return null;
    }

    /// <summary>The programs from a given set that a check command starts, in lower case.</summary>
    /// <param name="command">The check command.</param>
    /// <param name="programs">The program names to look for.</param>
    internal static IReadOnlySet<string> ProgramsUsed(string command, IReadOnlySet<string> programs)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string segment in CommandSeparators().Split(command))
        {
            string? first = FirstWordOf(segment);
            if (first is null || IsDirectoryChange(first))
            {
                continue;
            }

            if (programs.Contains(Path.GetFileNameWithoutExtension(first)))
            {
                used.Add(Path.GetFileNameWithoutExtension(first).ToLowerInvariant());
            }
        }

        return used;
    }

    /// <summary>Whether the machine can run a program a check starts: a shell built-in, a program on the PATH, or a script inside the project.</summary>
    /// <param name="program">The program's name as the check writes it.</param>
    /// <param name="root">The project folder, or null when there is none.</param>
    /// <param name="programExists">Tells whether a program is on the PATH.</param>
    internal static bool IsRunnable(string program, string? root, Func<string, bool> programExists)
    {
        if (BuiltIns.Contains(program) || programExists(program))
        {
            return true;
        }

        // A script in the project: ./gradlew, .\build.ps1, scripts/check.sh.
        if (root is not null && (program.Contains('/') || program.Contains('\\')))
        {
            string full = Resolve(root, program);
            return File.Exists(full);
        }

        return false;
    }

    /// <summary>Whether a word is meant as a program name rather than the first word of a sentence: it starts in lower case, or has a dot or a dash.</summary>
    /// <param name="word">The word to test.</param>
    internal static bool LooksLikeProgram(string word) =>
        word.Length > 0 && (char.IsLower(word[0]) || word.Contains('.') || word.Contains('-'));

    // The words of a command segment, quotes off and empty ones left out.
    private static string[] WordsOf(string segment) =>
        Tokens().Matches(segment).Select(match => match.Value.Trim('"', '\'')).Where(word => word.Length > 0).ToArray();

    // The first word of a command segment, quotes off; null when it has none.
    private static string? FirstWordOf(string segment) =>
        Tokens().Matches(segment).Select(match => match.Value.Trim('"', '\'')).FirstOrDefault();
}
