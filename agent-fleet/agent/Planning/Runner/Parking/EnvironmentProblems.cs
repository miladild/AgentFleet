using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// Reads the output of a failed check for a problem with the worker's setup (a missing tool or SDK, or a workspace that
/// cannot run the step), as opposed to a problem with the step's own code.
/// </summary>
internal static class EnvironmentProblems
{
    /// <summary>The reason the output points at a problem with the worker's setup, or null when it points at the step's own code.</summary>
    internal static string? BlockReason(string output)
    {
        if (output.StartsWith("Blocked by unattended plan policy:", StringComparison.OrdinalIgnoreCase))
        {
            return "the requested command exceeds the local-only capabilities allowed during unattended plan retries";
        }

        if (output.StartsWith("Worker workspace unavailable:", StringComparison.OrdinalIgnoreCase))
        {
            return "the selected worker workspace could not complete verification or sync changes to the hub";
        }

        if (Regex.IsMatch(output,
                @"(?:No compatible \.NET SDK (?:was|could be) found|No \.NET SDKs? were found|NETSDK1045|MSB4236)",
                RegexOptions.IgnoreCase))
        {
            return "the required .NET SDK is not installed or cannot be selected on the selected worker.";
        }

        Match missing = Regex.Match(output,
            @"(?:the term\s+)?(?:'|""|“|”)?(?<program>[\w.+-]+)(?:'|""|“|”)?\s+is not recognized as (?:an internal or external command|the name)|(?:^|[\r\n])[^\r\n]*?\b(?<unix>dotnet|node|npm|npx|yarn|pnpm|python(?:3)?|py)\s*:\s*(?:command not found|not found)",
            RegexOptions.IgnoreCase);
        string? program = missing.Success
            ? missing.Groups["program"].Success ? missing.Groups["program"].Value : missing.Groups["unix"].Value
            : null;
        if (program is not null && CheckDefects.IsRuntimeProgram(program))
        {
            return $"the required {program} executable is missing from the selected worker's PATH.";
        }

        return null;
    }

    /// <summary>Whether a reason from BlockReason is about a missing toolchain: the .NET SDK, or a program that is not on the worker's PATH.</summary>
    internal static bool IsToolchainIssue(string reason) =>
        reason.StartsWith("the required .NET SDK", StringComparison.OrdinalIgnoreCase) ||
        reason.StartsWith("the required ", StringComparison.OrdinalIgnoreCase) &&
        reason.Contains(" executable is missing", StringComparison.OrdinalIgnoreCase);
}
