using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>One well-known failure signature and the short hint that goes with it.</summary>
/// <param name="Name">A stable name, used to count how often the hint was already given.</param>
/// <param name="AllOf">Patterns that must all match the check's output (case-insensitive) for the hint to apply.</param>
/// <param name="Text">The hint, in plain words: one or two sentences, without code.</param>
internal sealed record KnownFailureHint(string Name, IReadOnlyList<Regex> AllOf, string Text)
{
    /// <summary>The longest stretch of one line that is examined; a longer line is cut, so a pattern cannot run for long on it.</summary>
    internal const int MaxLineCharacters = 2000;

    /// <summary>
    /// Whether every pattern of the signature matches the output. Lines are cut to <see cref="MaxLineCharacters"/> and a pattern that
    /// runs out of time counts as no match, so a pathological output never throws or hangs the message it is meant for.
    /// </summary>
    /// <param name="output">The check's output.</param>
    public bool AppliesTo(string output)
    {
        string examined = CapLines(output);
        return AllOf.All(pattern =>
        {
            try
            {
                return pattern.IsMatch(examined);
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }
        });
    }

    private static string CapLines(string output)
    {
        if (output.Length <= MaxLineCharacters)
        {
            return output;
        }

        string[] lines = output.Split('\n');
        return lines.All(line => line.Length <= MaxLineCharacters)
            ? output
            : string.Join('\n', lines.Select(line => line.Length > MaxLineCharacters ? line[..MaxLineCharacters] : line));
    }
}

/// <summary>
/// A small table of failure signatures that a small model cannot work out from the raw text, each with a short hint that is added
/// to the repair message (and to the rewrite request). A hint is given at most twice per step and a message carries at most two.
/// </summary>
internal static class KnownFailureHints
{
    /// <summary>How many times one hint is given to one step before it is left out.</summary>
    internal const int MaxTimesPerHint = 2;

    /// <summary>How many hints one message carries.</summary>
    internal const int MaxPerMessage = 2;

    /// <summary>The name of the hint that points a test without its framework to the node test runner; it is given to node runner projects only.</summary>
    internal const string NodeRunnerHintName = "test-framework-not-installed";

    /// <summary>The name of the hint for a test that imports an assertion helper node:test does not have, or a test library that is not installed; it is given to node runner projects only.</summary>
    internal const string NodeRunnerImportHintName = "node-test-import-not-available";

    private static Regex Pattern(string text) => new(text, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>The known signatures, in the order their hints are given when several apply.</summary>
    internal static IReadOnlyList<KnownFailureHint> All { get; } =
    [
        new("unconnectable-address", [Pattern(@"EADDRNOTAVAIL"), Pattern(@"0\.0\.0\.0|::")],
            "A test connects to the address 0.0.0.0 (or ::) which cannot be connected to on every system. " +
            "Listen on port 0 and fetch http://127.0.0.1:<port> using server.address().port, not the address text."),
        new("port-in-use", [Pattern(@"EADDRINUSE")],
            "A test listens on a fixed port that is already taken. Listen on port 0 and read the port from server.address()."),
        new("request-before-listening", [Pattern(@"ECONNREFUSED"), Pattern(@"fetch failed")],
            "The test sent a request before its server was listening. Wait for the listening event (or the listen callback) before the first request."),
        new(NodeRunnerImportHintName,
            [Pattern(@"The requested module 'node:test' does not provide an export named|Cannot find (?:package|module) '(?:chai|jest|@jest/globals|vitest)'")],
            "The node test runner (node:test) exports only describe, it, test, before, after, beforeEach, afterEach and mock: it has no expect, jest or vi. " +
            "Import assert from \"node:assert/strict\" and use assert.equal, assert.deepEqual, assert.ok or assert.throws. Do not install chai, jest or vitest."),
        new("wrong-import-path", [Pattern(@"Cannot find module|ERR_MODULE_NOT_FOUND")],
            "An import path is wrong: check the file name, folder and extension used in the import (ES module imports need the file extension)."),
        new("mixed-module-styles", [Pattern(@"ERR_REQUIRE_ESM|Cannot use import statement outside a module")],
            "The file mixes module styles: use the same import style as the other files of the project."),
        new(NodeRunnerHintName,[Pattern(@"\b(?:describe|it|test|expect|beforeEach|afterEach|before|after)\s+is not defined")],
            "The test uses a test framework that is not installed (describe/it/expect without an import). " +
            "Use the node test runner: import { describe, it } from \"node:test\" and import assert from \"node:assert/strict\", and use assert instead of expect. Do not install jest."),
        new("test-never-finishes",
            [Pattern(@"test timed out|Promise resolution is still pending|cancelledByParent|[✖✗×][^\r\n]*\((?:[5-9]\d{3}|\d{5,})(?:\.\d+)?\s*ms\)")],
            "A test never finishes: it waits for an event, timer or promise that does not happen. " +
            "Make the test finish by itself (resolve it from the code under test, clear timers, close servers) instead of waiting."),
    ];

    /// <summary>
    /// The hints to add to a message about this output: those whose signature matches and that were not given
    /// <see cref="MaxTimesPerHint"/> times yet, at most <see cref="MaxPerMessage"/>. The count of each returned hint is raised in
    /// <paramref name="given"/>, so the caller keeps one dictionary per step.
    /// </summary>
    /// <param name="output">The check's output.</param>
    /// <param name="given">How many times each hint (by name) was already given to the step; updated here.</param>
    /// <param name="nodeTestRunner">Whether the project's tests run on the node test runner (see <see cref="TestRunnerKind"/>); the hint about a missing test framework is given only then.</param>
    public static IReadOnlyList<string> Select(string? output, IDictionary<string, int> given, bool nodeTestRunner = false)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return [];
        }

        var chosen = new List<string>();
        foreach (KnownFailureHint hint in All)
        {
            if (chosen.Count >= MaxPerMessage)
            {
                break;
            }

            given.TryGetValue(hint.Name, out int times);
            if (times >= MaxTimesPerHint || !hint.AppliesTo(output) || (hint.Name is NodeRunnerHintName or NodeRunnerImportHintName && !nodeTestRunner))
            {
                continue;
            }

            given[hint.Name] = times + 1;
            chosen.Add(hint.Text);
        }

        return chosen;
    }
}
