using System.Text.RegularExpressions;

namespace AgentFleet;

// Small text helpers that more than one part of the runner shares: cutting a long text, joining two notes, and reading the
// summary and the machine out of a model's reply.
internal static partial class RunText
{
    private static readonly char[] LineBreaks = ['\r', '\n'];

    // The text cut to at most the limit characters; a shorter text is returned as it is.
    internal static string Cut(string text, int limit) => text.Length <= limit ? text : text[..limit];

    // Joins two notes with a space. A second note that is empty or blank is left out, and so is an empty first one.
    internal static string JoinNotes(string first, string? second) =>
        string.IsNullOrWhiteSpace(second) ? first : string.IsNullOrWhiteSpace(first) ? second : $"{first} {second}";

    // The model's closing sentence becomes the step's note. The router appends a "via <node>"
    // footer to every answer; that is not part of what was done.
    internal static string Summarize(string text)
    {
        string cleaned = ViaFooter().Replace(text ?? string.Empty, string.Empty).Trim();
        string oneLine = string.Join(' ', cleaned.Split(LineBreaks, StringSplitOptions.RemoveEmptyEntries)).Trim();
        return oneLine.Length <= 300 ? oneLine : oneLine[..300].TrimEnd() + "...";
    }

    // The machine that answered, from the router's "via <node>" footer.
    internal static string? ViaNode(string? text)
    {
        Match match = ViaFooter().Match(text ?? string.Empty);
        return match.Success ? match.Groups["node"].Value : null;
    }

    [GeneratedRegex(@"\s*_?[—-]\s*via (?<node>[a-z0-9-]+)_?\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex ViaFooter();
}
