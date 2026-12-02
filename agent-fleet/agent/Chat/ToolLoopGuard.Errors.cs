namespace AgentFleet;

/// <summary>
/// Error checks on tool results. The guard uses them to decide whether a repeated result counts as no progress.
/// </summary>
internal static partial class ToolLoopGuard
{
    /// <summary>A tool result that says the call failed: an error line, a failure, or a command that exited with a non-zero code.</summary>
    public static bool IsError(string result)
    {
        string output = result.TrimStart();
        if (output.StartsWith("Error:", StringComparison.OrdinalIgnoreCase) ||
            output.StartsWith("Failed:", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        const string exitCodePrefix = "Exit code:";
        if (output.StartsWith(exitCodePrefix, StringComparison.OrdinalIgnoreCase))
        {
            int end = output.IndexOfAny(['\r', '\n']);
            string value = (end < 0 ? output[exitCodePrefix.Length..] : output[exitCodePrefix.Length..end]).Trim();
            return int.TryParse(value, out int exitCode) && exitCode != 0;
        }

        return false;
    }

    /// <summary>True when the result is an error or an explicit "Unchanged:" result, so a repeat of it counts as no progress.</summary>
    public static bool IsNoProgress(string result) =>
        IsError(result) || result.StartsWith("Unchanged:", StringComparison.Ordinal);
}
