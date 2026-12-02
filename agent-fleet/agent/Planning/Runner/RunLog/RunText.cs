using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// Small text helpers that more than one part of the runner shares: cutting a long text, joining two notes, and reading the
/// summary and the machine out of a model's reply.
/// </summary>
internal static partial class RunText
{
    private static readonly char[] LineBreaks = ['\r', '\n'];

    /// <summary>
    /// The text cut to at most the limit characters; a shorter text is returned as it is.
    /// </summary>
    internal static string Cut(string text, int limit) => TextClip.Cut(text, limit, "");

    /// <summary>
    /// Joins two notes with a space. A second note that is empty or blank is left out, and so is an empty first one.
    /// </summary>
    internal static string JoinNotes(string first, string? second) =>
        string.IsNullOrWhiteSpace(second) ? first : string.IsNullOrWhiteSpace(first) ? second : $"{first} {second}";

    /// <summary>
    /// The model's closing sentence becomes the step's note. The router appends a footer that names the machine that answered ("via"
    /// and the machine name) to every answer; that footer is not part of what was done.
    /// </summary>
    internal static string Summarize(string text)
    {
        string cleaned = ViaFooter().Replace(text ?? string.Empty, string.Empty).Trim();
        string oneLine = string.Join(' ', cleaned.Split(LineBreaks, StringSplitOptions.RemoveEmptyEntries)).Trim();
        return TextClip.Cut(oneLine, 300, trimEnd: true);
    }

    /// <summary>
    /// The machine that answered, read from the footer the router appends to its reply.
    /// </summary>
    internal static string? ViaNode(string? text)
    {
        Match match = ViaFooter().Match(text ?? string.Empty);
        return match.Success ? match.Groups["node"].Value : null;
    }

    [GeneratedRegex(@"\s*_?[—-]\s*via (?<node>[a-z0-9-]+)_?\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex ViaFooter();
}
