using System.Text;
using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// Shapes the code-wrong paragraph of a ruling before it is handed to the step's worker as a note: a sentence that names a file which
/// is neither one of the step's own files nor in the failure text is dropped (a ruler once blamed a file from an earlier step), and a
/// long paragraph is cut at a sentence or word boundary so the note stays short.
/// </summary>
internal static partial class RulingNote
{
    /// <summary>The most characters of a paragraph forwarded to the worker.</summary>
    internal const int MaxCharacters = 300;

    // A path with a folder, or a bare file name with a source-code extension. Plain words such as "Node.js" are not file names here.
    [GeneratedRegex(@"(?<![\w./\\-])(?<path>(?:[\w.@-]+[/\\])+[\w.@-]+\.[A-Za-z]{1,5}|[\w@-][\w.@-]*\.(?:cs|csx|ts|tsx|jsx|mjs|cjs|py|java|go|rs|rb|php|cpp|hpp|c|h|swift|kt|json|yml|yaml|toml|xml|html|css|md)\b(?!\s*\())(?::(?:line\s+)?\d+(?::\d+)?)?", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex FilePath();

    [GeneratedRegex(@"(?<=[.!?])\s+", RegexOptions.CultureInvariant)]
    private static partial Regex SentenceEnd();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Spaces();

    /// <summary>
    /// The paragraph as the worker is given it: sentences naming a foreign file removed, then cut to <see cref="MaxCharacters"/>.
    /// A short paragraph that names no foreign file is returned unchanged.
    /// </summary>
    /// <param name="paragraph">The paragraph the ruler wrote.</param>
    /// <param name="stepFiles">The files the step lists, as the plan names them (paths, folders or patterns).</param>
    /// <param name="failureText">What the check printed; a file it names is not foreign.</param>
    internal static string ForWorker(string paragraph, IReadOnlyList<string> stepFiles, string? failureText) =>
        Cut(WithoutForeignFiles(paragraph, stepFiles, failureText));

    /// <summary>The paragraph without the sentences that name a file that is not the step's own and not in the failure text.</summary>
    /// <param name="paragraph">The paragraph the ruler wrote.</param>
    /// <param name="stepFiles">The files the step lists.</param>
    /// <param name="failureText">What the check printed.</param>
    internal static string WithoutForeignFiles(string paragraph, IReadOnlyList<string> stepFiles, string? failureText)
    {
        if (string.IsNullOrWhiteSpace(paragraph) || !FilePath().IsMatch(paragraph))
        {
            return paragraph;
        }

        string[] sentences = SentenceEnd().Split(paragraph.Trim());
        string[] kept = [.. sentences.Where(sentence => !NamesForeignFile(sentence, stepFiles, failureText))];
        if (kept.Length > 0)
        {
            return string.Join(' ', kept);
        }

        // Every sentence names a foreign file: keep the words and take only the names out.
        string stripped = FilePath().Replace(paragraph, match => IsForeign(match.Groups["path"].Value, stepFiles, failureText) ? string.Empty : match.Value);
        return Spaces().Replace(stripped, " ").Trim();
    }

    /// <summary>The paragraph cut to <see cref="MaxCharacters"/> at the last sentence end that fits, else the last word end, with no ellipsis.</summary>
    /// <param name="paragraph">The paragraph to shorten.</param>
    internal static string Cut(string paragraph)
    {
        string text = paragraph.Trim();
        if (text.Length <= MaxCharacters)
        {
            return text;
        }

        var kept = new StringBuilder();
        foreach (string sentence in SentenceEnd().Split(text))
        {
            int length = kept.Length == 0 ? sentence.Length : kept.Length + 1 + sentence.Length;
            if (length > MaxCharacters)
            {
                break;
            }

            kept.Append(kept.Length == 0 ? string.Empty : " ").Append(sentence);
        }

        // A short opening sentence alone loses the substance; it is used only when it keeps a fair share of the cap.
        if (kept.Length >= MaxCharacters / 2)
        {
            return kept.ToString();
        }

        string head = text[..MaxCharacters];
        int space = head.LastIndexOfAny([' ', '\t', '\r', '\n']);
        // A cut that lands exactly at a word end keeps that word.
        if (char.IsWhiteSpace(text[MaxCharacters]))
        {
            space = MaxCharacters;
        }

        string cut = space > 0 ? head[..space] : head;
        return cut.TrimEnd(' ', ',', ';', ':', '-', '(', '\t', '\r', '\n');
    }

    private static bool NamesForeignFile(string sentence, IReadOnlyList<string> stepFiles, string? failureText) =>
        FilePath().Matches(sentence).Any(match => IsForeign(match.Groups["path"].Value, stepFiles, failureText));

    private static bool IsForeign(string path, IReadOnlyList<string> stepFiles, string? failureText)
    {
        string normal = path.Replace('\\', '/').TrimStart('.', '/');
        if (failureText is not null && (failureText.Replace('\\', '/').Contains(normal, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        foreach (string listed in stepFiles)
        {
            string declared = listed.Replace('\\', '/').Trim().TrimStart('.', '/').TrimEnd('/');
            if (declared.Length == 0)
            {
                continue;
            }

            if (declared.IndexOfAny(['*', '?']) >= 0)
            {
                if (FleetPlanContext.Names(declared, normal))
                {
                    return false;
                }

                continue;
            }

            bool bare = !normal.Contains('/');
            if (string.Equals(normal, declared, StringComparison.OrdinalIgnoreCase) ||
                normal.EndsWith("/" + declared, StringComparison.OrdinalIgnoreCase) ||
                declared.EndsWith("/" + normal, StringComparison.OrdinalIgnoreCase) ||
                normal.StartsWith(declared + "/", StringComparison.OrdinalIgnoreCase) ||
                (bare && string.Equals(normal, Path.GetFileName(declared), StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }
        }

        return true;
    }
}
