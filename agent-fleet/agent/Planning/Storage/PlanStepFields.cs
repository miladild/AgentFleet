namespace AgentFleet;

/// <summary>
/// The values one step's field lines ("- Tier: light", "- Files: ...") set. A field line whose name is not one of the known
/// fields is the step's check.
/// </summary>
internal sealed class PlanStepFields
{
    /// <summary>The requested tier in lower case (for example heavy, standard or light); null when not set.</summary>
    public string? Tier { get; private set; }

    /// <summary>The name of the parallel group the step belongs to; null when the step runs on its own.</summary>
    public string? ParallelGroup { get; private set; }

    /// <summary>The command that verifies the step; null when the step has none.</summary>
    public string? Check { get; private set; }

    /// <summary>The rescue setting in lower case (worker-only or allow-hub-rescue); null to use the plan's.</summary>
    public string? Rescue { get; private set; }

    /// <summary>The second-opinion setting in lower case (auto or off); null to use the plan's.</summary>
    public string? Review { get; private set; }

    /// <summary>The files the step names, with quotes removed; empty when none are listed.</summary>
    public string[] Files { get; private set; } = [];

    /// <summary>The step numbers that must finish first; null when the field is absent or names none.</summary>
    public int[]? DependsOn { get; private set; }

    /// <summary>The step's own count of automatic retries; null to use the plan's.</summary>
    public int? Retries { get; private set; }

    /// <summary>
    /// Applies one field line. The name is lower case with its spaces removed, as the field lines are read, and a name that is
    /// not a known field sets the step's check.
    /// </summary>
    public void Apply(string name, string value)
    {
        switch (name)
        {
            case "tier":
                Tier = FirstWord(value)?.ToLowerInvariant();
                break;
            case "parallelgroup":
                ParallelGroup = NoneToNull(Unquote(value));
                break;
            case "depends" or "dependson":
                int[] numbers = PlanGraph.ParseStepNumbers(value);
                DependsOn = numbers.Length > 0 ? numbers : null;
                break;
            case "retries":
                Retries = int.TryParse(FirstWord(value), out int count) ? count : null;
                break;
            case "rescue":
                Rescue = FirstWord(value)?.ToLowerInvariant();
                break;
            case "review":
                Review = FirstWord(value)?.ToLowerInvariant();
                break;
            case "files":
                Files = value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                    .Select(Unquote).Where(file => NoneToNull(file) is not null).ToArray();
                break;
            default:
                Check = NoneToNull(Unquote(value));
                break;
        }
    }

    private static string? FirstWord(string value) =>
        Unquote(value).Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();

    private static string Unquote(string value)
    {
        string text = value.Trim();
        while (text.Length >= 2 && text[0] == '`' && text[^1] == '`')
        {
            text = text[1..^1].Trim();
        }

        return text;
    }

    private static string? NoneToNull(string value) =>
        value.Trim().TrimEnd('.').ToLowerInvariant() is "" or "none" or "-" or "n/a" ? null : value.Trim();
}
