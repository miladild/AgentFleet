using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// Finds JavaScript and TypeScript tests that read a script of the plan as text and only look for words in it. Such a test passes as
/// soon as the words are there, whatever the code does. A file that also runs code it read (with eval, Function, node:vm or a process) is left alone.
/// </summary>
internal static partial class SourceTextTests
{
    [GeneratedRegex(@"(?<comment>//[^\r\n]*|/\*[\s\S]*?\*/)|'(?:[^'\\\r\n]|\\.)*'|""(?:[^""\\\r\n]|\\.)*""|`(?:[^`\\]|\\[\s\S])*`")]
    private static partial Regex CommentOrString();

    [GeneratedRegex(@"\b(?:eval|Function|runIn\w*|vm|child_process)\b")]
    private static partial Regex RunsText();

    [GeneratedRegex(@"\b(?:const|let|var)\s+(?<name>[\w$]+)[^=;\r\n]*=\s*(?:await\s+)?(?:[\w$]+\.)*readFile(?:Sync)?\s*\((?<arguments>" + ToStatementEnd + ")")]
    private static partial Regex ReadsFile();

    // Up to the semicolon, or to the line break after a closing bracket or quote where the code has no semicolons.
    private const string ToStatementEnd = @"(?:(?!(?<=[)""'`][ \t]*)\r?\n)[^;])*";

    [GeneratedRegex(@"^\s*(?<name>[\w$]+)\s*[,)]")]
    private static partial Regex FirstArgumentName();

    [GeneratedRegex(@"[""'`](?<text>[^""'`\r\n]*)[""'`]")]
    private static partial Regex Literal();

    /// <summary>One line per place where a test file reads a script of the plan and only looks for words in it.</summary>
    /// <param name="test">The test file.</param>
    /// <param name="planFiles">The files that the plan's steps name, inside the project folder.</param>
    internal static IReadOnlyList<string> Find(TestFileText test, IEnumerable<string> planFiles)
    {
        if (!ScriptTests.IsScript(test.Path)) return [];

        string code = WithoutComments(test.Text);
        if (RunsText().IsMatch(code)) return [];

        // A script outside any folder is not judged: a test may write and read a file of that name in a folder of its own.
        string[] scripts = [.. planFiles.Select(file => file.Replace('\\', '/')).Where(file => file.Contains('/') && ScriptTests.IsScript(file) && !TestPaths.IsTestPath(file))];
        var found = new List<string>();
        foreach ((Match read, string path) in FileReads(code))
        {
            if (scripts.FirstOrDefault(script => path.EndsWith("/" + script, StringComparison.OrdinalIgnoreCase)) is { } script &&
                OnlyLooksForWords(code, read))
            {
                found.Add($"{test.Path} line {code.AsSpan(0, read.Index).Count('\n') + 1} reads {script}");
            }
        }

        return found;
    }

    /// <summary>The text with its comments as blanks, so that positions and line numbers stay the same.</summary>
    internal static string WithoutComments(string text) => CommentOrString().Replace(text, found =>
        found.Groups["comment"].Success ? Regex.Replace(found.Value, @"[^\n]", " ") : found.Value);

    /// <summary>Each variable that is given the text of a file (the group "name" of the match), with the path as far as the code shows it.</summary>
    /// <param name="code">The test file's text without its comments.</param>
    internal static IEnumerable<(Match Read, string Path)> FileReads(string code) =>
        ReadsFile().Matches(code).Select(read => (read, PathOf(code, read.Index, read.Groups["arguments"].Value)));

    // The path's quoted parts joined by slashes, taken from the call at this place, or from the variable that the call is given. A copy
    // that the test made of a file is that file.
    private static string PathOf(string code, int at, string source)
    {
        Match variable = FirstArgumentName().Match(source);
        if (variable.Success)
        {
            string name = Regex.Escape(variable.Groups["name"].Value);
            if (CopyInto(name).Matches(code[..at]).LastOrDefault() is { } copy)
            {
                return PathOf(code, copy.Index, copy.Groups["from"].Value + ")");
            }

            Match? assigned = Regex.Matches(code[..at], $@"\b(?:const|let|var)\s+{name}\b[^=;\r\n]*=(?<value>{ToStatementEnd})").LastOrDefault();
            source = assigned?.Groups["value"].Value ?? string.Empty;
        }

        IEnumerable<string> parts = Literal().Matches(source).Select(literal => literal.Groups["text"].Value.Replace('\\', '/').Trim('/'));
        return "/" + string.Join('/', parts.TakeWhile(part => !part.StartsWith("utf", StringComparison.OrdinalIgnoreCase)));
    }

    // Where a file is copied to the path in this variable: copyFile(from, name), or writeFile(name, readFile(from)).
    private static Regex CopyInto(string name) => new(
        $@"\bcopyFile(?:Sync)?\s*\(\s*(?<from>[^;]*?)\s*,\s*{name}\s*[,)]|" +
        $@"\bwriteFile(?:Sync)?\s*\(\s*{name}\s*,\s*(?:await\s+)?(?:[\w$]+\.)*readFile(?:Sync)?\s*\((?<from>[^;]*?)\)");

    // Every mention of the text up to the next declaration of the name searches it. Anything else may use it for real.
    private static bool OnlyLooksForWords(string code, Match read)
    {
        string name = Regex.Escape(read.Groups["name"].Value);
        string rest = code[(read.Index + read.Length)..];
        Match again = Regex.Match(rest, $@"\b(?:const|let|var)\s+{name}\b");
        if (again.Success) rest = rest[..again.Index];

        int mentions = Regex.Count(rest, $@"(?<![\w$.]){name}(?![\w$])");
        // A search whose result is kept may cut out code to run it.
        int searches = Regex.Count(rest, $@"(?<![\w$.]){name}\s*\.\s*includes\s*\(|(?<![\w$.]|=\s*){name}\s*\.\s*(?:match|indexOf|search)\s*\(|" +
            $@"\bassert\.(?:match|doesNotMatch)\s*\(\s*{name}\b|\.test\s*\(\s*{name}\s*\)|\bexpect\s*\(\s*{name}\s*\)\s*\.(?:not\s*\.\s*)?to(?:Match|Contain)\b");
        return mentions > 0 && searches == mentions;
    }

    /// <summary>What the model is told about the tests found.</summary>
    internal static string Feedback(IReadOnlyList<string> found) =>
        "These tests only look for words in the source text, so they pass whatever the code does: " + string.Join("; ", found.Take(5)) + ". " +
        "Run the code instead and check what it does: import the module and call it. For a script made for the browser, take the function " +
        "from its text and run it with node:vm and simple stand-ins for the page.";
}
