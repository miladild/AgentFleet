using System.Text;
using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// The Markdown parser: the title, goal, working directory and bullets above the steps, then one section per step.
/// </summary>
internal static partial class PlanFile
{
    /// <summary>
    /// Parses a plan file's Markdown into its title, goal, working folder, notes and steps. Throws FormatException when the
    /// text has no "## Step" section.
    /// </summary>
    public static PlanFileContent Parse(string markdown, string? defaultWorkingDirectory, string fallbackTitle = "Plan")
    {
        string[] lines = markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        int firstStep = Array.FindIndex(lines, line => StepHeading().IsMatch(line));
        if (firstStep < 0)
        {
            throw new FormatException("it has no \"## Step 1: title\" sections.");
        }

        string[] preamble = lines[..firstStep];
        string title = ParseTitle(preamble, fallbackTitle);
        string? workingDirectory = ParseWorkingDirectory(preamble, defaultWorkingDirectory);
        string goal = Paragraph(preamble, "goal") is { Length: > 0 } text ? text : title;
        List<string> assumptions = [.. Bullets(preamble, "decisions"), .. Bullets(preamble, "assumptions")];
        List<string> risks = Bullets(preamble, "risks");

        return new PlanFileContent(title, goal, workingDirectory, new PlanFileNotes(assumptions, risks), ParseSteps(lines, firstStep));
    }

    private static string ParseTitle(string[] preamble, string fallbackTitle)
    {
        string title = preamble.Select(line => TitleHeading().Match(line)).FirstOrDefault(match => match.Success)?.Groups[1].Value.Trim()
                       ?? fallbackTitle;
        title = PlanPrefix().Replace(title, string.Empty).Trim();
        if (title.Length > 0 && char.IsLower(title[0]))
        {
            title = char.ToUpperInvariant(title[0]) + title[1..];
        }

        return title;
    }

    private static string? ParseWorkingDirectory(string[] preamble, string? defaultWorkingDirectory) =>
        preamble.Select(line => WorkingDirectoryLine().Match(line)).FirstOrDefault(match => match.Success)?.Groups[1].Value.Trim()
        ?? defaultWorkingDirectory;

    // Each "## Step" heading starts a step that runs up to the next "#" or "##" heading.
    private static List<PlanStepInput> ParseSteps(string[] lines, int firstStep)
    {
        var steps = new List<PlanStepInput>();
        int index = firstStep;
        while (index < lines.Length)
        {
            Match heading = StepHeading().Match(lines[index]);
            int end = index + 1;
            while (end < lines.Length && !SectionHeading().IsMatch(lines[end]))
            {
                end++;
            }

            steps.Add(Step(heading.Groups[1].Value.Trim(), lines[(index + 1)..end]));

            // Any other "## " section after the steps (notes, an appendix) is not a step.
            index = end;
            while (index < lines.Length && !StepHeading().IsMatch(lines[index]))
            {
                index++;
            }
        }

        return steps;
    }

    // The text after "Goal:" up to the next blank line.
    private static string Paragraph(string[] lines, string label)
    {
        int start = Array.FindIndex(lines, line => LabelLine(label).IsMatch(line));
        if (start < 0)
        {
            return string.Empty;
        }

        var text = new StringBuilder(LabelLine(label).Replace(lines[start], string.Empty).Trim());
        for (int line = start + 1; line < lines.Length && !string.IsNullOrWhiteSpace(lines[line]); line++)
        {
            text.Append(' ').Append(lines[line].Trim());
        }

        return text.ToString().Trim();
    }

    // The "- " bullets under "Decisions:"; an indented line continues the bullet above it.
    private static List<string> Bullets(string[] lines, string label)
    {
        var items = new List<string>();
        int start = Array.FindIndex(lines, line => LabelLine(label).IsMatch(line));
        if (start < 0)
        {
            return items;
        }

        for (int line = start + 1; line < lines.Length; line++)
        {
            if (Bullet().Match(lines[line]) is { Success: true } bullet)
            {
                items.Add(bullet.Groups[1].Value.Trim());
            }
            else if (items.Count > 0 && lines[line].StartsWith(' ') && !string.IsNullOrWhiteSpace(lines[line]))
            {
                items[^1] += " " + lines[line].Trim();
            }
            else if (items.Count > 0 || !string.IsNullOrWhiteSpace(lines[line]))
            {
                break;
            }
        }

        return items;
    }

    private static Regex LabelLine(string label) =>
        new($@"^\s*(?:\*\*)?{label}(?:\*\*)?\s*:(?:\*\*)?", RegexOptions.IgnoreCase);

    [GeneratedRegex(@"^#\s+(.+)$")]
    private static partial Regex TitleHeading();

    [GeneratedRegex(@"^plan\s*:\s*", RegexOptions.IgnoreCase)]
    private static partial Regex PlanPrefix();

    [GeneratedRegex(@"^##\s+Step\s+\d+\s*[:.)\-]?\s*(.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex StepHeading();

    [GeneratedRegex(@"^#{1,2}\s")]
    private static partial Regex SectionHeading();

    [GeneratedRegex(@"^\s*(?:\*\*)?Working directory(?:\*\*)?\s*:\s*(?:\*\*)?\s*`?([^`]+?)`?\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex WorkingDirectoryLine();

    [GeneratedRegex(@"^\s*[-*]\s+(.+)$")]
    private static partial Regex Bullet();
}
