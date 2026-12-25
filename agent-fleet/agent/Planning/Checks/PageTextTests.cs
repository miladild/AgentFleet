using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// Finds JavaScript and TypeScript tests that are named after something that happens on a page, such as key presses, but only look for
/// words in the page's file. An attribute in the markup makes such a test pass while no code handles the event.
/// </summary>
internal static partial class PageTextTests
{
    // What a test's name promises, and the words that show that a test does cause or check it.
    private sealed record PageEvent(Regex Promise, Regex Exercise);

    private static readonly PageEvent[] Events =
    [
        new(KeysPromise(), KeysExercise()),
        new(ClickPromise(), ClickExercise()),
        new(AnnouncePromise(), AnnounceExercise()),
    ];

    [GeneratedRegex(@"(?i)\bkeyboard\b|\barrow keys?\b|\bkey ?(?:down|up|press|handling)\b|\b(?:enter|escape) key\b")]
    private static partial Regex KeysPromise();

    [GeneratedRegex(@"\bArrow(?:Up|Down|Left|Right)\b|(?i:\bkey(?:down|up|press)|KeyboardEvent)|[""'`](?:Enter|Escape)[""'`]")]
    private static partial Regex KeysExercise();

    [GeneratedRegex(@"(?i)\bclick(?:s|ed|ing)\b")]
    private static partial Regex ClickPromise();

    [GeneratedRegex(@"(?i)click|press|submit")]
    private static partial Regex ClickExercise();

    [GeneratedRegex(@"(?i)\bannounc\w+")]
    private static partial Regex AnnouncePromise();

    [GeneratedRegex(@"(?i)announc|\blive")]
    private static partial Regex AnnounceExercise();

    // The page says something about the event, as a help page does: "lists the keyboard shortcuts".
    [GeneratedRegex(@"(?i)\b(?:lists|mentions|documents|describes|explains)(?:\s+[\w-]+){0,2}\s+(?:keyboard|arrow|key|enter|escape|click|announc)")]
    private static partial Regex WritesAbout();

    // A test that starts a program looks at what the program made of the page.
    [GeneratedRegex(@"\b(?:execFile|execSync|spawn)\w*\s*\(")]
    private static partial Regex StartsProgram();

    [GeneratedRegex(@"(?i)\.html?$")]
    private static partial Regex PageFile();

    // A value cut out of another one: "const section = html.match(...)".
    [GeneratedRegex(@"\b(?:const|let|var)\s+(?<name>[\w$]+)[^=;\r\n]*=\s*(?<from>[\w$]+)\s*(?:\??\.|\[)")]
    private static partial Regex TakenFrom();

    // An assertion with the name of the value it looks at: "assert.match(html, ...)", "expect(html)" or "assert.ok(/x/.test(html))".
    [GeneratedRegex(@"(?<![\w$.])(?:assert(?:\.\w+)*|expect)\s*\(\s*!?\s*(?:/[^\r\n]*?/\w*\s*\.\s*test\s*\(\s*)?(?<name>[\w$]*)")]
    private static partial Regex Assertion();

    /// <summary>One line per test that promises an event and only reads the page, when no other test of the step causes or checks that event.</summary>
    /// <param name="tests">The test files the step wrote.</param>
    /// <param name="planFiles">The files that the plan's steps name, inside the project folder.</param>
    internal static IReadOnlyList<string> Find(IReadOnlyList<TestFileText> tests, IEnumerable<string> planFiles)
    {
        // A page outside any folder is not judged: a test may write and read a file of that name in a folder of its own.
        string[] pages = [.. planFiles.Select(file => file.Replace('\\', '/')).Where(file => file.Contains('/') && PageFile().IsMatch(file))];
        if (pages.Length == 0) return [];

        var readers = new List<(string Name, string Place)>();
        var others = new List<string>();
        foreach (TestFileText file in tests.Where(file => ScriptTests.IsScript(file.Path)))
        {
            string code = SourceTextTests.WithoutComments(file.Text);
            HashSet<string> pageTexts = PageTexts(code, pages);
            foreach (ScriptTest test in ScriptTests.In(file.Text))
            {
                string body = code[test.Start..test.End];
                if (!StartsProgram().IsMatch(body) && OnlyLooksAt(pageTexts, body))
                {
                    readers.Add((test.Opener, $"{file.Path} line {code.AsSpan(0, test.Start).Count('\n') + 1}"));
                }
                else
                {
                    others.Add(test.Opener + body);
                }
            }
        }

        PageEvent[] untested = [.. Events.Where(happening => !others.Any(test => happening.Promise.IsMatch(test) || happening.Exercise.IsMatch(test)))];
        return [.. readers.Where(reader => !WritesAbout().IsMatch(reader.Name) && untested.Any(happening => happening.Promise.IsMatch(reader.Name)))
            .Select(reader => $"{reader.Place}: {reader.Name.TrimEnd('{', ' ')}")];
    }

    // The variables that only ever hold the text of a page of the plan.
    private static HashSet<string> PageTexts(string code, string[] pages) =>
        [.. SourceTextTests.FileReads(code)
            .GroupBy(read => read.Read.Groups["name"].Value)
            .Where(reads => reads.All(read => pages.Any(page => read.Path.EndsWith("/" + page, StringComparison.OrdinalIgnoreCase))) &&
                reads.Count() == Regex.Count(code, $@"\b(?:const|let|var)\s+(?:|[{{\[][^=;]*?(?<![\w$])){Regex.Escape(reads.Key)}(?![\w$])"))
            .Select(reads => reads.Key)];

    // Whether the test has assertions and each one starts with the page's text or with a part cut out of it.
    private static bool OnlyLooksAt(HashSet<string> pageTexts, string body)
    {
        var names = new HashSet<string>(pageTexts);
        foreach (Match taken in TakenFrom().Matches(body))
        {
            if (names.Contains(taken.Groups["from"].Value)) names.Add(taken.Groups["name"].Value);
        }

        MatchCollection assertions = Assertion().Matches(body);
        return assertions.Count > 0 && assertions.All(assertion => names.Contains(assertion.Groups["name"].Value));
    }

    /// <summary>What the model is told about the tests found.</summary>
    internal static string Feedback(IReadOnlyList<string> found) =>
        "These tests are named after something that happens (keys, clicks, announcements), but they only look for words in the page file, so they " +
        "pass when the markup is there and no code does it: " + string.Join("; ", found.Take(5)) + ". " +
        "Add tests that run the page's script with simple stand-ins for the page, make it happen and check the result. " +
        ClassicScripts.EventAdvice + " A test of the markup alone may stay beside them.";
}
