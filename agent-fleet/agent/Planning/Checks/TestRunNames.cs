using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>The tests one run of a check named, so that a later run can tell which tests passed before and fail now.</summary>
/// <param name="Failing">The tests the runner reported as failed.</param>
/// <param name="Passing">The tests it reported as passed; empty for a runner that only counts them.</param>
/// <param name="Total">How many tests its summaries count, or 0 when it printed no count.</param>
internal sealed partial record TestRunNames(IReadOnlyList<string> Failing, IReadOnlyList<string> Passing, int Total)
{
    // dotnet test: "Total:    41" or "Total tests: 41"; node: "ℹ tests 107" or "# tests 107".
    [GeneratedRegex(@"\bTotal(?: tests)?:\s*(?<count>\d+)|^[#ℹ]\s*tests\s+(?<count>\d+)\s*$", RegexOptions.Multiline)]
    private static partial Regex CountedTests();

    // The duration a runner prints after a name: "(1.2ms)", "[< 1 ms]" or a bare "3ms".
    [GeneratedRegex(@"\s+(?:[\[(][<\s]*\d[\d.,]*\s*m?s[\])]|\d+ms)$")]
    private static partial Regex Duration();

    // pytest adds the error to the name of a failed test: "test_a.py::test_x - AssertionError: ...".
    [GeneratedRegex(@"(?<=::.+) - .*$")]
    private static partial Regex PytestError();

    /// <summary>A run that says nothing about any test: no test is known to have passed in it.</summary>
    public static TestRunNames Unknown { get; } = new([], [], 0);

    /// <summary>Reads a check's whole output (not the shortened one). Null when no test result is to be trusted: the code does not build, or no test is named or counted.</summary>
    public static TestRunNames? Read(string output)
    {
        string text = TestOutputText.StripAnsi(output);
        if (PlanFailure.BuildBroken(text))
        {
            return null;
        }

        string[] lines = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        string[] failing = Distinct(lines.Select(PlanFailure.FailedTestName));
        string[] passing = Distinct(lines.Select(TestOutputText.PassedTestName).Where(name => name is not null && !TestOutputText.IsTestFileResult(name)));
        int total = CountedTests().Matches(text).Sum(match => int.TryParse(match.Groups["count"].Value, out int count) ? count : 0) +
                    TestRunnerSummary.Read(text).Total;
        return failing.Length + passing.Length + total == 0 ? null : new TestRunNames(failing, passing, total);
    }

    /// <summary>
    /// The tests that fail in this run and passed in the earlier one. When the earlier run did not name every test that passed, a test
    /// counts as passed there only if both runs counted the same number of tests: otherwise it may be a new test, or one that did not run.
    /// </summary>
    public IReadOnlyList<string> BrokenSince(TestRunNames? before)
    {
        if (before is null)
        {
            return [];
        }

        HashSet<string> failedBefore = Keys(before.Failing);
        HashSet<string> passedBefore = Keys(before.Passing);
        bool sameTests = before.Passing.Count + before.Failing.Count < before.Total && before.Total == Total;
        return [.. Failing.Where(name => !failedBefore.Contains(Key(name)) &&
            (sameTests || passedBefore.Contains(Key(name)) || passedBefore.Contains(WithoutSuite(Key(name)))))];
    }

    private static string[] Distinct(IEnumerable<string?> names) =>
        [.. names.OfType<string>().Select(name => PlanFailure.NormalizeLine(Duration().Replace(name, string.Empty))).Where(name => name.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)];

    private static HashSet<string> Keys(IEnumerable<string> names) => names.Select(Key).ToHashSet(StringComparer.OrdinalIgnoreCase);

    // The name that a passing and a failing line of the same test share.
    private static string Key(string name) => PytestError().Replace(name, string.Empty);

    // jest names a failed test "suite › name" and a passed one only "name".
    private static string WithoutSuite(string name) => name[(name.LastIndexOf(" › ", StringComparison.Ordinal) is var at and >= 0 ? at + 3 : 0)..];
}
