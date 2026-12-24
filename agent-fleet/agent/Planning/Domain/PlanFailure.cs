using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>The class a failed round falls into. The class decides whether the repair ladder goes on.</summary>
internal enum FailureClass
{
    /// <summary>The model server or the infrastructure failed, not the step.</summary>
    Infra,
    /// <summary>The worker's machine or toolchain cannot run the step.</summary>
    Environment,
    /// <summary>
    /// The verify command itself is broken, for example a syntax or missing-input error in the check.
    /// </summary>
    CheckDefect,
    /// <summary>The round changed code or narrowed the failures, so another round may help.</summary>
    CodeProgress,
    /// <summary>The same failures came back and no file changed.</summary>
    Stall,
    /// <summary>The round made tests fail that passed before the step's changes, so it is no progress even when fewer tests fail.</summary>
    Regression,
    /// <summary>The model made no edit and changed no file.</summary>
    NoOp,
    /// <summary>A failure the rules do not recognise.</summary>
    Unknown
}

/// <summary>The short signature of a check's output: its value, how many items it holds and those items.</summary>
internal sealed record FailureFingerprint(string Value, int Size, IReadOnlyList<string> Items);

/// <summary>What one repair round left behind, for the next round's classification to compare with.</summary>
internal sealed record FailureRound(
    string? Signature,
    int SignatureSize,
    int FilesChanged,
    bool EditToolCalled);

/// <summary>
/// The exception that ended a round, as the failure rules read it: its text, and the kind of failure the runner sorted it into
/// (FailureExceptions, in Planning/Runner/Verification, is where the exception types are named).
/// </summary>
internal sealed record FailureCause(string Text, FailureCauseKind Kind);

/// <summary>The kinds of exception that end a round. Each kind maps to a failure class.</summary>
internal enum FailureCauseKind
{
    /// <summary>The round tried to use a path that the runner refuses.</summary>
    PathRefused,
    /// <summary>The model server or the backend could not be reached.</summary>
    Infrastructure,
    /// <summary>The model or the service refused the request for lack of credentials.</summary>
    Unauthorized,
    /// <summary>Any other exception.</summary>
    Other
}

/// <summary>Failure classification and the failure signature of a check's output.</summary>
internal static partial class PlanFailure
{
    [GeneratedRegex(@"\b(?:error|fatal error)\s+(?<code>(?:CS|TS|MSB|NETSDK)\d+)\b", RegexOptions.IgnoreCase)]
    private static partial Regex CompilerErrorCode();

    [GeneratedRegex(@"^\s*(?:FAILED|FAIL(?:ED)?|✖|✗|×)\s+(?<name>.+?)\s*(?:\(\s*\d+(?:\.\d+)?\s*(?:ms|s)\s*\))?\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex FailedTestLine();

    [GeneratedRegex(@"^\s*Failed\s+(?<name>[\w./\\:<>` -]+?)(?:\s+\[\s*\d+(?:\.\d+)?\s*(?:ms|s)\s*\])?\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex XunitFailedLine();

    // dotnet test prints a failed test with its duration: "Failed Shop.CartTests.Adds(count: 2) [< 1 ms]".
    [GeneratedRegex(@"^\s*[Ff]ailed\s+(?<name>\S.*?)\s+[\[(][<\s]*\d[\d.,]*\s*m?s[\])]\s*$")]
    private static partial Regex DotnetFailedLine();

    [GeneratedRegex(@"\b\d+(?:\.\d+)?\s*(?:ms|msec|milliseconds?|seconds?|secs?|s)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ElapsedTime();

    [GeneratedRegex(@"(?:[A-Za-z]:[\\/]|/)[^\s:]+")]
    private static partial Regex AbsolutePath();

    [GeneratedRegex(@"\s+in\s+\d+(?:\.\d+)?\s*(?:ms|s|seconds?)\b", RegexOptions.IgnoreCase)]
    private static partial Regex DurationSuffix();

    [GeneratedRegex(@"(?:ParserError|UnexpectedToken|MissingEndCurlyBrace|SyntaxError|syntax error|unexpected token)", RegexOptions.IgnoreCase)]
    private static partial Regex CheckSyntaxError();

    [GeneratedRegex(@"(?:\bSyntaxError\b|\bIndentationError\b|\bParserError\b|\berror\s+(?:CS|TS)\d+|\bBuild FAILED\b|could not compile|compilation (?:failed|error))", RegexOptions.IgnoreCase)]
    private static partial Regex BuildBrokenOutput();

    // esbuild (tsx, vite) prints "Transform failed with N error(s):" and then the file position of each error; swc prints "Failed to parse source".
    [GeneratedRegex(@"Transform failed with \d+ errors?:\s*[\r\n]+[^\r\n]*:\d+:\d+: ERROR:|name:\s*'TransformError'|Failed to parse source", RegexOptions.IgnoreCase)]
    private static partial Regex TransformFailure();

    // A parser's "Unexpected token" that names the source file and line it is in, on the same line.
    [GeneratedRegex(@"Unexpected token[^\r\n]*\.(?:[cm]?[jt]sx?|py|cs):\d+|\.(?:[cm]?[jt]sx?|py|cs):\d+[^\r\n]*Unexpected token", RegexOptions.IgnoreCase)]
    private static partial Regex UnexpectedTokenInSource();

    // A project source file named with its line, or as Python names it ("x.py", line 3): where a syntax error came from.
    [GeneratedRegex(@"\.(?:[cm]?[jt]sx?|py|cs)(?::\d+|""|',\s*line\s+\d+|\(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex SourceFileLocation();

    [GeneratedRegex(@"^\s*ℹ tests (?<count>\d+)\s*$")]
    private static partial Regex NodeTestCount();

    [GeneratedRegex(@"^(?:CS|TS|MSB|NETSDK)\d+$", RegexOptions.IgnoreCase)]
    private static partial Regex BuildErrorCode();

    [GeneratedRegex(@"(?:llama-server(?:\.exe)?[^\r\n]{0,80}not found|not found[^\r\n]{0,80}llama-server)", RegexOptions.IgnoreCase)]
    private static partial Regex MissingLlamaServer();

    [GeneratedRegex(@"(?:Worker workspace unavailable:|access is denied|permission denied|unauthorizedaccess|no compatible \.NET SDK|no \.NET SDKs? were found|NETSDK1045|MSB4236)", RegexOptions.IgnoreCase)]
    private static partial Regex EnvironmentFailure();

    [GeneratedRegex(@"(?:command not found|is not recognized as an internal or external command|file not found|cannot find the file|the system cannot find the path)", RegexOptions.IgnoreCase)]
    private static partial Regex MissingCheckInput();

    /// <summary>
    /// Every failing item the check printed, sorted, with no limit. FailureSignature keeps only the first 40 of them for the
    /// repair ladder; a rule that must see every failure (a dispute) reads this list instead.
    /// </summary>
    public static IReadOnlyList<string> FailingItems(string? checkOutput) =>
        FailingItemsIn(TestOutputText.StripAnsi(checkOutput));

    // namesOnly leaves out the runner's "failing tests:" header and the file-level lines that name a test file: they name no test.
    // The dispute reader keeps the file-level lines, because a file that did not load may be the step's own test file.
    private static string[] FailingItemsIn(string output, bool namesOnly = false)
    {
        var items = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var jestBlocks = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var jestMarks = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (TestOutputText.PassedTestName(line) is not null) continue;
            if (JestBlockName(line) is { } block && NormalizeLine(block) is { Length: > 0 } blockName) jestBlocks.Add(blockName);
            if (JestFailedMark().Match(line) is { Success: true } mark && NormalizeLine(mark.Groups["name"].Value) is { Length: > 0 } markName)
            {
                jestMarks.Add(markName);
            }

            if (CompilerErrorCode().Match(line) is { Success: true } code)
            {
                items.Add(code.Groups["code"].Value.ToUpperInvariant());
            }

            Match failed = FailedTestLine().Match(line);
            if (!failed.Success) failed = XunitFailedLine().Match(line);
            if (failed.Success && !(namesOnly && TestOutputText.SpecFailingHeader().IsMatch(line)))
            {
                string name = NormalizeLine(failed.Groups["name"].Value);
                if (namesOnly && TestOutputText.BareTestFile().IsMatch(failed.Groups["name"].Value.Trim())) continue;
                if (name.Length > 0) items.Add(name);
            }
        }

        // jest names a failing test twice, as "✕ name" (verbose runs) and as the "● suite › name" block; the block names the whole path,
        // so the short name is only used when no block was printed. The names of a failing test then do not depend on the reporter.
        items.UnionWith(jestBlocks.Count > 0 ? jestBlocks : jestMarks);
        return [.. items];
    }

    /// <summary>
    /// The signature of a check's output: the failing test names when there are any, otherwise a hash of its last
    /// lines, so that two rounds can be compared.
    /// </summary>
    public static FailureFingerprint FailureSignature(string? checkOutput)
    {
        string output = TestOutputText.StripAnsi(checkOutput);
        // A run in which no test ran names no failing test to count, whatever line it prints as failing.
        string[] found = NoTestRan(output) ? [] : FailingItemsIn(output, namesOnly: true);
        if (found.Length > 0)
        {
            string[] names = [.. found.Take(40)];
            return new FailureFingerprint(string.Join('\n', names), names.Length, names);
        }

        string[] normalized = [.. output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(NormalizeLine)
            .Where(line => line.Length > 0 && !IsSummaryLine(line))
            .TakeLast(40)];
        if (normalized.Length == 0) return new FailureFingerprint(string.Empty, 0, []);

        string stable = string.Join('\n', normalized);
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(stable))).ToLowerInvariant();
        return new FailureFingerprint($"sha256:{hash}", 1, []);
    }

    /// <summary>The check printed compile, syntax or build errors: the code does not build, so no test result is to be trusted.</summary>
    internal static bool BuildBroken(string? checkOutput)
    {
        if (string.IsNullOrEmpty(checkOutput)) return false;
        string output = TestOutputText.StripAnsi(checkOutput);
        // A failing line that names a test is not a build error, whatever words the name uses; one that prints a compiler error code is.
        // Nor are the details printed under it: a test that ran and failed may quote any error the code under test threw.
        string[] lines = WithoutTestFailureDetails(output).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        string unnamed = string.Join('\n', lines.Where(line => !NamesATest(line)));
        return BuildBrokenOutput().IsMatch(unnamed) || TransformFailure().IsMatch(output) ||
               lines.Any(line => !char.IsWhiteSpace(line[0]) && !NamesATest(line) && UnexpectedTokenInSource().IsMatch(line)) ||
               TestFileDidNotLoad(output) || NoTestRan(output);
    }

    // A suite that threw while it was being built: node prints it as failing and counts no test at all. A check may print one
    // count per test run it made, so no test ran only when all of them add up to none.
    private static bool NoTestRan(string output)
    {
        int? tests = null;
        bool failed = false;
        foreach (string line in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (NodeTestCount().Match(line) is { Success: true } count && int.TryParse(count.Groups["count"].Value, out int counted))
            {
                tests = (tests ?? 0) + counted;
            }

            failed |= FailedTestLine().IsMatch(line) && !TestOutputText.SpecFailingHeader().IsMatch(line);
        }

        return failed && tests == 0;
    }

    // The runners' own spellings of a failing test: FAIL/FAILED (jest, pytest), the symbols (node:test, TAP). FailedTestLine ignores case,
    // so a lower-case or mixed-case "fail" is an ordinary word in build and install output and does not count.
    private static readonly string[] RunnerFailureStarts = ["FAIL ", "FAILED ", "✖", "✗", "×"];

    /// <summary>True when a check's output is a test run: a failing test line, or the count of tests node prints at its end.</summary>
    internal static bool IsTestRunOutput(string? output)
    {
        if (string.IsNullOrWhiteSpace(output)) return false;
        foreach (string line in TestOutputText.StripAnsi(output).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (NodeTestCount().IsMatch(line)) return true;
            if (FailedTestLine().IsMatch(line) && RunnerFailureStarts.Any(start => line.TrimStart().StartsWith(start, StringComparison.Ordinal))) return true;
            // dotnet test prints a failing test with its duration in brackets: "Failed Namespace.Test [12 ms]".
            if (XunitFailedLine().IsMatch(line) && line.Contains('[')) return true;
        }

        return false;
    }

    /// <summary>
    /// The output without the details a runner prints under a test that ran and failed: the lines indented deeper than the line
    /// naming the test (node's "✖ name", TAP's "not ok 1 - name", jest's "● name"), and the blank lines among them. Those details
    /// are the test's assertion message and stack, which may quote any error the code under test threw ("SyntaxError: Unexpected
    /// token" from a JSON parse), so they say nothing about whether the code builds. A line that names a test file and not a test
    /// (a file that did not load), and jest's "Test suite failed to run", keep their details: those are load errors. The lines of the
    /// tests that passed are left out too: their names may hold any word.
    /// </summary>
    internal static string WithoutTestFailureDetails(string output)
    {
        var kept = new StringBuilder(output.Length);
        int? detailsDeeperThan = null;
        foreach (string line in output.Split('\n'))
        {
            string bare = line.TrimEnd('\r');
            if (detailsDeeperThan is int indent)
            {
                if (bare.Trim().Length == 0 || Indent(bare) > indent) continue;
                detailsDeeperThan = null;
            }

            if (TestOutputText.PassedTestName(bare) is not null) continue;
            kept.Append(line).Append('\n');
            if (FailedTestName(bare) is not null) detailsDeeperThan = Indent(bare);
        }

        return kept.ToString();
    }

    private static int Indent(string line) => line.Length - line.TrimStart().Length;

    [GeneratedRegex(@"^\s*not ok \d+(?:\s*-\s*|\s+)(?<name>.+?)\s*(?:#[^\r\n]*)?$")]
    private static partial Regex TapFailedLine();

    [GeneratedRegex(@"^\s*●\s+(?<name>\S.*?)\s*$")]
    private static partial Regex JestFailedBlock();

    // jest's verbose reporter (and vitest's list reporter) mark a failing test "✕ name (3 ms)".
    [GeneratedRegex(@"^\s*✕\s+(?<name>\S.*?)\s*(?:\(\s*\d+(?:\.\d+)?\s*(?:ms|s)\s*\))?\s*$")]
    private static partial Regex JestFailedMark();

    /// <summary>The test a jest "● suite › name" block header names, or null for any other line, and for the headers that name no test.</summary>
    private static string? JestBlockName(string line)
    {
        if (JestFailedBlock().Match(line) is not { Success: true } block) return null;
        string name = block.Groups["name"].Value.Trim();
        // "Test suite failed to run" is a load failure and "Console" a log block; a trailing colon is a warning ("Validation Warning:").
        return name is "Test suite failed to run" or "Console" || name.EndsWith(':') ? null : name;
    }

    /// <summary>The name on a line that a test runner prints for a test that ran and failed, or null for any other line.</summary>
    internal static string? FailedTestName(string line)
    {
        if (TestOutputText.SpecFailingHeader().IsMatch(line) || CompilerErrorCode().IsMatch(line)) return null;
        // Only the runners' own spellings: an ordinary "Failed to parse source" line names no test.
        Match named = FailedTestLine().Match(line);
        if (!RunnerFailureStarts.Any(start => line.TrimStart().StartsWith(start, StringComparison.Ordinal))) named = Match.Empty;
        if (!named.Success) named = DotnetFailedLine().Match(line);
        if (!named.Success) named = TapFailedLine().Match(line);
        if (!named.Success && JestFailedBlock().Match(line) is { Success: true } jest)
        {
            named = jest;
            if (jest.Groups["name"].Value is "Test suite failed to run" or "Console") return null;
        }

        string name = named.Groups["name"].Value.Trim();
        return named.Success && !TestOutputText.BareTestFile().IsMatch(name) ? name : null;
    }

    private static bool NamesATest(string line) =>
        (FailedTestLine().IsMatch(line) || XunitFailedLine().IsMatch(line) || JestFailedMark().IsMatch(line) || JestBlockName(line) is not null) &&
        !CompilerErrorCode().IsMatch(line);

    // A test file that did not load is printed as the one failure, and node counts it as the one test that ran: no test ran at all.
    // A failing line that names a test, or a count of tests that differs from the file lines, means the file did load.
    // node prints each failure twice, once as it runs and once more under its "failing tests:" recap, so files are counted once each.
    private static bool TestFileDidNotLoad(string output)
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int? tests = null;
        foreach (string line in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (NodeTestCount().Match(line) is { Success: true } count && int.TryParse(count.Groups["count"].Value, out int counted))
            {
                tests = counted;
            }

            Match failed = FailedTestLine().Match(line);
            if (!failed.Success) failed = XunitFailedLine().Match(line);
            if (!failed.Success || TestOutputText.SpecFailingHeader().IsMatch(line)) continue;
            string name = failed.Groups["name"].Value.Trim();
            if (!TestOutputText.BareTestFile().IsMatch(name)) return false;
            files.Add(name);
        }

        return files.Count > 0 && tests == files.Count;
    }

    private static bool InSourceFile(string evidence)
    {
        string[] lines = evidence.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        for (int index = 0; index < lines.Length; index++)
        {
            if (!CheckSyntaxError().IsMatch(lines[index])) continue;
            for (int above = Math.Max(0, index - 5); above <= index; above++)
            {
                if (SourceFileLocation().IsMatch(lines[above])) return true;
            }
        }

        return false;
    }

    /// <summary>A failure signature item that is a compiler or build error code (CS1002, TS2322) and not a failing test.</summary>
    internal static bool IsBuildErrorCode(string item) => BuildErrorCode().IsMatch(item);

    /// <summary>The text says that the llama-server program is missing: the model server cannot start, which is the machine's failure.</summary>
    internal static bool IsMissingLlamaServer(string text) => MissingLlamaServer().IsMatch(text);

    /// <summary>The text with each path (a drive path or a slash path) replaced as a failing line is, so a test name can be compared with the line.</summary>
    internal static string WithPathsNormalized(string text) => AbsolutePath().Replace(text, "<path>");

    /// <summary>The line with what differs from run to run (durations, paths, line numbers) replaced, so that two runs can be compared.</summary>
    internal static string NormalizeLine(string line)
    {
        string normalized = DurationSuffix().Replace(line, string.Empty);
        normalized = ElapsedTime().Replace(normalized, "<time>");
        normalized = AbsolutePath().Replace(normalized, "<path>");
        normalized = Regex.Replace(normalized, @"(?<=\bline\s)\d+\b|(?<=\bchar\s)\d+\b", "<n>", RegexOptions.IgnoreCase);
        normalized = Regex.Replace(normalized, @"\s+", " ").Trim();
        return normalized.Length <= 300 ? normalized : normalized[..300];
    }

    private static bool IsSummaryLine(string line) =>
        line.StartsWith("Exit code:", StringComparison.OrdinalIgnoreCase) ||
        line.StartsWith("--- stdout", StringComparison.OrdinalIgnoreCase) ||
        line.StartsWith("--- stderr", StringComparison.OrdinalIgnoreCase) ||
        line.StartsWith("Test run ", StringComparison.OrdinalIgnoreCase) && line.Contains("passed", StringComparison.OrdinalIgnoreCase);
}
