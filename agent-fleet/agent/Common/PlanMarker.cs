using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// The marker that names a plan inside a chat message. Every plan-related tool result carries it, so a later request
/// can find which plan a conversation belongs to just by reading its own history. Chat, machine and context code read
/// it without the store.
/// </summary>
internal static partial class PlanMarker
{
    /// <summary>The marker text for a plan id, as it appears in a chat message.</summary>
    public static string Marker(string id) => $"[plan:{id}]";

    /// <summary>The plan id that a chat message's marker names, or null when the text carries no marker.</summary>
    public static string? FindMarkerId(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        Match match = MarkerPattern().Match(text);
        return match.Success ? match.Groups["id"].Value : null;
    }

    [GeneratedRegex(@"\[plan:(?<id>[0-9a-f]{32})\]")]
    private static partial Regex MarkerPattern();
}
