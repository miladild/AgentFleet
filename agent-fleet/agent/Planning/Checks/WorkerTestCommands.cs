using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// Places the flags of a worker's plain node test command: the per-test limit and the force-exit flag, after the first node test
/// flag of the command. The helpers here are shared with the step check's forced rerun, which places only the force-exit flag.
/// </summary>
internal static partial class WorkerTestCommands
{
    /// <summary>The per-test limit a worker's own node test command gets: a test that runs longer than this fails by itself.</summary>
    internal const string WorkerTestTimeoutFlag = "--test-timeout=30000";

    /// <summary>
    /// The flags added to a worker's own plain node test command when it has neither: exit when the tests are done, and fail one test
    /// that runs past the per-test limit, so one hanging test does not hold the whole command until its own limit.
    /// </summary>
    internal const string WorkerTestFlags = "--test-force-exit " + WorkerTestTimeoutFlag;

    // The first "--test" flag of a node command (node, tsx, or either through npx), as a whole word (not --test-name-pattern and the like).
    [GeneratedRegex(@"^(?<head>\s*(?:npx\s+(?:(?:-y|--yes)\s+)?)?(?:node|tsx)\s(?:[^&|;]*?\s)?)--test(?=\s|$)", RegexOptions.CultureInvariant)]
    private static partial Regex NodeTestFlag();

    // The characters that chain or pipe commands in a shell, besides "&&".
    private static readonly char[] ChainCharacters = ['|', ';'];

    /// <summary>
    /// The command a worker's plain node test call runs: the same command with the per-test limit added after "--test", and the
    /// force-exit flag too when the worker did not add it. A piped or chained command gets the flags in its first node test command
    /// (wherever it stands in the line, so after "cd app &amp;&amp;" too); the rest of the text is kept as the worker wrote it. Null when
    /// the command already sets a per-test limit, or when none of its commands is a node test command. A step's own check is not
    /// changed by this (see ForcedExitCrash.FirstRunForcedExitFlags).
    /// </summary>
    internal static string? WorkerTestCommand(string? command)
    {
        if (command is null || command.Contains("--test-timeout", StringComparison.Ordinal))
        {
            return null;
        }

        string flags = command.Contains("--test-force-exit", StringComparison.Ordinal) ? WorkerTestTimeoutFlag : WorkerTestFlags;
        if (OpenHandlePreload.FirstNodeTestCommand(command) is not { } place)
        {
            return null;
        }

        // The test run gets the flags; everything before it and after it is kept as the worker wrote it.
        return WithFlagsAfterTest(command[place.Start..place.End], flags) is { } changed
            ? string.Concat(command.AsSpan(0, place.Start), changed, command.AsSpan(place.End))
            : null;
    }

    // The position of the first "&&", "|" or ";" in a command, or -1 when it has none. A single "&" (a redirect such as 2>&1) is not one.
    private static int FirstChainOperator(string command)
    {
        int and = command.IndexOf("&&", StringComparison.Ordinal);
        int other = command.IndexOfAny(ChainCharacters);
        return and < 0 ? other : other < 0 ? and : Math.Min(and, other);
    }

    /// <summary>
    /// The command with the flags put right after its first "--test" flag, or null when the command is empty, chains or pipes
    /// commands, or is not a node test command.
    /// </summary>
    internal static string? WithFlagsAfterTest(string? command, string flags)
    {
        if (string.IsNullOrWhiteSpace(command) || FirstChainOperator(command) >= 0)
        {
            return null;
        }

        Match flag = NodeTestFlag().Match(command);
        return flag.Success ? string.Concat(flag.Groups["head"].Value, "--test ", flags, command.AsSpan(flag.Length)) : null;
    }
}
