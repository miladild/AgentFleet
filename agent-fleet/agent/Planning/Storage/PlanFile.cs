namespace AgentFleet;

/// <summary>The parsed content of a plan file: its title, goal, working folder, notes and steps.</summary>
internal sealed record PlanFileContent(
    string Title,
    string Goal,
    string? WorkingDirectory,
    PlanFileNotes Notes,
    IReadOnlyList<PlanStepInput> Steps);

/// <summary>
/// Reads a plan written as Markdown in the fleet's plan format, without a model in between. Measured: asked to carry
/// out a detailed plan file, the model that writes the plan kept every step, tier and check but cut each step's instructions to a
/// sentence or two, and the machine that runs a step sees only that step. Read here, every step keeps its
/// instructions exactly as written.
///
/// <code>
/// # Title
/// Working directory: `C:\src\project`      (optional; else the file's folder)
/// Goal: what the plan achieves.            (optional; else the title)
/// Decisions: (or Assumptions:)             (optional bullets)
/// Risks:                                   (optional bullets)
/// ## Step 1: Title
/// - Tier: heavy | standard | light
/// - Parallel group: name                   (optional)
/// - Depends: 1, 3                          (optional: steps that must finish first; else the one before)
/// - Retries: 0                             (optional: automatic retries of this step when it would be parked, 0 to 5; else the plan's)
/// - Rescue: worker-only                    (optional: worker-only | allow-hub-rescue for this step; else the plan's)
/// - Review: off                            (optional: auto | off, the second opinion on this step; else the plan's)
/// - Files: `a.ts`, `b.ts`
/// - Check: `npm test`
/// Everything after those lines is the step's instructions.
/// </code>
/// The reading is split across files: this one reads the file from disk, PlanFile.Parse.cs parses the Markdown,
/// PlanFile.Step.cs reads one step's section, and PlanFile.Mentions.cs finds the plan file a request names.
/// </summary>
internal static partial class PlanFile
{
    /// <summary>The largest plan file that is read, in bytes; a bigger file is refused.</summary>
    public const long MaxBytes = 200_000;

    /// <summary>
    /// Reads and parses a plan file from disk. Throws FormatException when the path is not a full path, the file does not
    /// exist, it is not a Markdown or text file, or it is larger than MaxBytes.
    /// </summary>
    public static PlanFileContent Read(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path.Trim()))
        {
            throw new FormatException("give the plan file's full path.");
        }

        string full = Path.GetFullPath(path.Trim());
        var info = new FileInfo(full);
        if (!info.Exists)
        {
            throw new FormatException($"{full} does not exist on the hub.");
        }

        if (info.Extension.ToLowerInvariant() is not (".md" or ".markdown" or ".txt"))
        {
            throw new FormatException($"{full} is not a Markdown or text file.");
        }

        if (info.Length > MaxBytes)
        {
            throw new FormatException($"{full} is larger than {MaxBytes / 1000} KB.");
        }

        return Parse(File.ReadAllText(full), info.DirectoryName, Path.GetFileNameWithoutExtension(full));
    }
}
