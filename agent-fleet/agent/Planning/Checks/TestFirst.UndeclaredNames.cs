using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// Refuses a tests step whose JavaScript or TypeScript test file uses a name it never imports or declares. Such a test fails as
/// required, but it can never pass: the implementation step cannot change the frozen test. Anything less than certain is accepted.
/// </summary>
internal static partial class TestFirst
{
    // The error and its first stack frame, as node's spec reporter ("ReferenceError [Error]: x is not defined", then "at ...") and
    // its TAP reporter (the error, name and stack fields) print them.
    [GeneratedRegex(@"(?m)^[ \t]*(?:ReferenceError(?: \[Error\])?: (?<name>[\p{L}_$][\w$]*) is not defined\r?\n[ \t]*at |" +
        @"error: '(?<name>[\p{L}_$][\w$]*) is not defined'\r?\n(?:[ \t]*code: [^\r\n]*\r?\n)?[ \t]*name: 'ReferenceError'\r?\n[ \t]*stack: \|-\r?\n[ \t]*)" +
        @"(?<frame>[^\r\n]+)")]
    private static partial Regex UndefinedNameThrown();

    // Comments and strings, so that a test title or a note that mentions the name is not read as code.
    [GeneratedRegex(@"//[^\r\n]*|/\*[\s\S]*?\*/|'(?:[^'\\\r\n]|\\.)*'|""(?:[^""\\\r\n]|\\.)*""|`(?:[^`\\]|\\[\s\S])*`")]
    private static partial Regex ScriptCommentOrString();

    // Code that may define a global: a module loaded only for what it does, evaluated code, or the global object itself.
    [GeneratedRegex(@"\b(?:globalThis|global|eval|runInThisContext)\b|(?m:^)[ \t]*(?:import[ \t]*""|(?:await[ \t]+)?(?:import|require)[ \t]*\()")]
    private static partial Regex MayDefineGlobals();

    [GeneratedRegex(@"(?i)\.[cm]?[jt]sx?$")]
    private static partial Regex ScriptFile();

    // Globals that a browser or another node version has: a test that misses one does not miss an import.
    private static readonly HashSet<string> RuntimeGlobals = new(StringComparer.Ordinal)
    {
        "window", "document", "navigator", "location", "history", "localStorage", "sessionStorage", "indexedDB", "fetch", "crypto",
        "WebSocket", "EventSource", "Event", "CustomEvent", "HTMLElement", "Element", "Node", "DOMParser", "XMLHttpRequest",
        "FormData", "File", "Blob", "requestAnimationFrame", "require", "module", "exports"
    };

    /// <summary>Refuses an accepted decision when a changed test file fails on a name that it neither imports nor declares.</summary>
    /// <param name="decision">The decision so far; one that is not accepted is returned as it is.</param>
    /// <param name="output">The output of the step's check.</param>
    /// <param name="changedTests">The test files the step changed, with their text.</param>
    internal static TestFirstDecision RefuseUndeclaredNames(TestFirstDecision decision, string? output, IReadOnlyList<TestFileText> changedTests)
    {
        if (!decision.Accepted) return decision;

        var undeclared = UndefinedNameThrown().Matches(output ?? string.Empty)
            .Select(thrown => (Name: thrown.Groups["name"].Value, File: FileOfFrame(thrown.Groups["frame"].Value, changedTests)))
            .Where(use => use.File is not null && !RuntimeGlobals.Contains(use.Name) && NeverDeclares(use.File.Text, use.Name))
            .Select(use => (use.Name, use.File!.Path))
            .Distinct()
            .ToArray();
        return undeclared.Length > 0 ? decision with { Outcome = "undeclared-name", Feedback = UndeclaredFeedback(undeclared) } : decision;
    }

    // A call of require with a quoted name, once strings are emptied. "require" in a regular expression or a method's name is not one.
    [GeneratedRegex(@"(?<![\w$.])require\s*\(\s*""""\s*\)")]
    private static partial Regex RequireCall();

    // Text that ScriptCommentOrString cannot tell from code: a template inside a template, or a lone backtick in a regular expression.
    [GeneratedRegex(@"\$\{[^}]*`")]
    private static partial Regex NestedTemplate();

    // Code that handles a missing require by itself.
    [GeneratedRegex(@"\btry\b(?:(?!\b(?:catch|finally)\b)[\s\S])*?\brequire\b(?:(?!\bfinally\b)[\s\S])*?\}\s*catch\b")]
    private static partial Regex GuardedRequire();

    private static bool CallsMissingRequire(string text)
    {
        string code = ScriptCommentOrString().Replace(text, "\"\"");
        return RequireCall().IsMatch(code) && !code.Contains('`') && !NestedTemplate().IsMatch(text) && !GuardedRequire().IsMatch(code) &&
            NeverDeclares(text, "require");
    }

    /// <summary>
    /// Refuses an accepted decision when an ES module test calls <c>require</c>, which node does not define there. The file is read
    /// because the output need not show it: the test stops earlier while the behaviour is missing, and fails on it once it exists.
    /// </summary>
    /// <param name="decision">The decision so far; one that is not accepted is returned as it is.</param>
    /// <param name="moduleTests">The test files the step changed that node's test runner loads as ES modules, with their text.</param>
    internal static TestFirstDecision RefuseRequireInModules(TestFirstDecision decision, IEnumerable<TestFileText> moduleTests)
    {
        if (!decision.Accepted) return decision;

        string[] paths = [.. moduleTests.Where(file => CallsMissingRequire(file.Text)).Select(file => file.Path)];
        return paths.Length > 0
            ? decision with
            {
                Outcome = "undeclared-name",
                Feedback = $"these tests can never pass, because they call `require`, which does not exist in an ES module: {string.Join(", ", paths)}. " +
                    "Use an `import` at the top of the file, or `await import()` inside the test"
            }
            : decision;
    }

    // The changed script the frame ends in. A frame of evaluated code ends in "<anonymous>:3:1" instead, so it names no file.
    private static TestFileText? FileOfFrame(string frame, IReadOnlyList<TestFileText> changedTests)
    {
        string location = frame.Replace('\\', '/');
        return changedTests.FirstOrDefault(file => ScriptFile().IsMatch(file.Path) &&
            Regex.IsMatch(location, $@"(?:^|[/( ]){Regex.Escape(file.Path)}:\d+:\d+\)?\s*$", RegexOptions.IgnoreCase));
    }

    // Every import, variable, destructuring and parameter writes the name without calling it or reading a member of it. So the file
    // is certain not to declare the name only when each mention does one of those, and none is a function declaration.
    private static bool NeverDeclares(string text, string name)
    {
        string code = ScriptCommentOrString().Replace(text, "\"\"");
        if (MayDefineGlobals().IsMatch(code)) return false;

        string escaped = Regex.Escape(name);
        int mentions = Regex.Count(code, $@"(?<![\w$.]){escaped}(?![\w$])|\.\.\.{escaped}(?![\w$])");
        int uses = Regex.Count(code, $@"(?<![\w$.]|\bfunction\s*\*?\s*){escaped}\s*(?:\(|\?\.|\.(?!\.))");
        return mentions > 0 && uses == mentions;
    }

    private static string UndeclaredFeedback(IReadOnlyList<(string Name, string Path)> undeclared)
    {
        string name = undeclared[0].Name;
        return "these tests can never pass, because they use a name that their file neither imports nor declares: " +
            string.Join(", ", undeclared.Select(use => $"`{use.Name}` in {use.Path}")) +
            $". Import it from the module that has it; {MissingModuleRemedy}, for example `const {{ {name} }} = await import(\"<path of the module>\")`";
    }

    private const string MissingModuleRemedy = "load a module that does not exist yet with `await import()` inside each test";

    // The remedy for a test file that did not load, when the step wrote a script.
    private static string MissingModuleHint(IReadOnlyList<string> changedFiles) =>
        changedFiles.Any(path => ScriptFile().IsMatch(path)) ? $"; {MissingModuleRemedy}, because a static import of it stops the whole file" : string.Empty;
}
