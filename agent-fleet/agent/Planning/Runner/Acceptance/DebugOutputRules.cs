using System.Text;
using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// The fixed rules of the debugging-output check (see PlanRunner's debugging-output part): the print and log calls that count,
/// the limits of the scan and of the message, and how a line is shortened for a message. Nothing here reads runner state.
/// </summary>
internal static class DebugOutputRules
{
    /// <summary>How many lines the extra round and the step-done note name before they only count the rest.</summary>
    internal const int DebugLinesShown = 10;

    /// <summary>How many changed files are read for debugging output, and how many bytes of each (the start of a larger file).</summary>
    internal const int DebugScanFiles = 40;
    private const long DebugScanBytesPerFile = 1024 * 1024;

    /// <summary>How much of a line the message shows.</summary>
    private const int DebugTextShown = 120;

    /// <summary>
    /// The print and log calls a line may use for DEBUG to count. The call name must be a whole word, and the uppercase DEBUG must
    /// come after its opening parenthesis on the same line. A lowercase "debug" in a message, or DEBUG inside a longer word, does not count.
    /// </summary>
    private const string DebugCallPattern =
        @"\b(?:console\.(?:log|debug|info|warn|error|trace)|print|println|Console\.Write(?:Line)?|Debug\.Write(?:Line)?|log\.(?:Print|Printf|Println)|logger\.\w+)\s*\(.*\bDEBUG\b";

    /// <summary>Matches a line that prints DEBUG through one of the print or log calls named in the pattern above it.</summary>
    internal static readonly Regex DebugCallLine = new(DebugCallPattern, RegexOptions.CultureInvariant);

    /// <summary>
    /// The extensions of documentation files, which are not read for debugging output: a markdown example or a changelog line
    /// that shows a print call is not left-over output.
    /// </summary>
    internal static readonly HashSet<string> DocumentExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".md", ".mdx", ".markdown", ".rst", ".adoc", ".txt"
    };

    /// <summary>
    /// Matches a console.log or print call that is not a member of another object. A step that adds one prints output its text
    /// did not ask for, unless the text speaks of logging or printing.
    /// </summary>
    internal static readonly Regex NewPrintCall = new(@"(?<![\w.])(?:console\.log|print)\s*\(", RegexOptions.CultureInvariant);

    private static readonly Regex LoggingWords = new(@"\b(?:log|logs|logging|logger|print|prints|printing|console)\b",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>Whether the step's title or text speaks of logging or printing, so a print call it adds is what it asked for.</summary>
    internal static bool StepAsksForLogging(PlanStep step) => LoggingWords.IsMatch($"{step.Title} {step.Detail}");

    /// <summary>The start of a file, up to the scan's byte limit, read as UTF-8 text.</summary>
    internal static string ReadStart(string path)
    {
        using FileStream stream = File.OpenRead(path);
        var buffer = new byte[Math.Min(DebugScanBytesPerFile, stream.Length)];
        int read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        return Encoding.UTF8.GetString(buffer, 0, read);
    }

    /// <summary>The text cut to the message's length, with three dots when it is cut.</summary>
    internal static string ShortenedText(string text) =>
        text.Length <= DebugTextShown ? text : text[..(DebugTextShown - 3)] + "...";
}
