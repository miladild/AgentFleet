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

    internal static readonly Regex DebugCallLine = new(DebugCallPattern, RegexOptions.CultureInvariant);

    // Documentation is not code: a markdown example or a changelog line that shows a print call is not left-over output.
    internal static readonly HashSet<string> DocumentExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".md", ".mdx", ".markdown", ".rst", ".adoc", ".txt"
    };

    // A print or log call a step adds is output the step's text did not ask for, unless the text speaks of logging or printing.
    internal static readonly Regex NewPrintCall = new(@"(?<![\w.])(?:console\.log|print)\s*\(", RegexOptions.CultureInvariant);

    private static readonly Regex LoggingWords = new(@"\b(?:log|logs|logging|logger|print|prints|printing|console)\b",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    internal static bool StepAsksForLogging(PlanStep step) => LoggingWords.IsMatch($"{step.Title} {step.Detail}");

    internal static string ReadStart(string path)
    {
        using FileStream stream = File.OpenRead(path);
        var buffer = new byte[Math.Min(DebugScanBytesPerFile, stream.Length)];
        int read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        return Encoding.UTF8.GetString(buffer, 0, read);
    }

    internal static string ShortenedText(string text) =>
        text.Length <= DebugTextShown ? text : text[..(DebugTextShown - 3)] + "...";
}
