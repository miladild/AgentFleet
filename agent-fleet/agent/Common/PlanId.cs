using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// A plan id is 32 lower-case hex characters. The check is what keeps an id safe to use in a file name, so every
/// store and workspace that takes an id from outside checks it here first.
/// </summary>
internal static partial class PlanId
{
    /// <summary>Whether the text is a well-formed plan id, so it can be used in a file name.</summary>
    public static bool IsValid(string? id) => id is not null && IdPattern().IsMatch(id);

    [GeneratedRegex("^[0-9a-f]{32}$")]
    private static partial Regex IdPattern();
}
