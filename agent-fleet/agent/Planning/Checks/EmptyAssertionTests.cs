using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// Finds assertions in JavaScript and TypeScript tests that hold whatever the code does, such as assert.ok(true). They stand where a
/// check should be. One that follows a call to say that it did not throw is found as well: the call fails the test by itself.
/// </summary>
internal static partial class EmptyAssertionTests
{
    private const string Literal = @"(?<value>true|false|null|undefined|-?\d+(?:\.\d+)?|'(?:[^'\\\r\n]|\\.)*'|""(?:[^""\\\r\n]|\\.)*""|`[^`\\$]*`)";

    [GeneratedRegex(@"(?<![\w$.])(?:assert(?:\.ok)?\s*\(\s*true\s*[,)]" +
        @"|assert\.(?:equal|strictEqual|deepEqual|deepStrictEqual)\s*\(\s*" + Literal + @"\s*,\s*\k<value>\s*[,)]" +
        @"|expect\s*\(\s*" + Literal + @"\s*\)\s*\.\s*(?:toBe|toEqual|toStrictEqual)\s*\(\s*\k<value>\s*\)" +
        @"|expect\s*\(\s*true\s*\)\s*\.\s*toBeTruthy\s*\()")]
    private static partial Regex CannotFail();

    /// <summary>One line per assertion that cannot fail, with its line and the test it is in.</summary>
    /// <param name="test">The test file.</param>
    internal static IReadOnlyList<string> Find(TestFileText test)
    {
        if (!ScriptTests.IsScript(test.Path)) return [];

        // The strings are needed to compare two values. An assertion that is itself part of a string is blank in the code alone.
        string code = ScriptTests.CodeOnly(test.Text);
        ScriptTest[] tests = [.. ScriptTests.In(test.Text)];
        string[] lines = test.Text.Split('\n');
        return [.. CannotFail().Matches(SourceTextTests.WithoutComments(test.Text))
            .Where(found => code[found.Index] != ' ')
            .Select(found =>
            {
                int line = code.AsSpan(0, found.Index).Count('\n');
                ScriptTest? around = tests.LastOrDefault(candidate => candidate.Start <= found.Index && found.Index < candidate.End);
                string name = around is null ? string.Empty : $" in {around.Opener.TrimEnd('{', ' ')}";
                return $"{test.Path} line {line + 1}: {lines[line].Trim()}{name}";
            })];
    }

    /// <summary>What the model is told about the assertions found.</summary>
    internal static string Feedback(IReadOnlyList<string> found) =>
        "These assertions can never fail, so they check nothing: " + string.Join("; ", found.Take(5)) + ". " +
        "Assert the result itself: what the code returned, changed or called. When the test cannot see that yet, give the fake page or " +
        "fake fetch what it needs, such as a list of the calls it got, and check that. Removing the assertion is not enough.";
}
