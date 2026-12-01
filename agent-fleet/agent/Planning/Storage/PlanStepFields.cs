namespace AgentFleet;

// The values one step's field lines ("- Tier: light", "- Files: ...") set. A field not listed here is the step's check.
internal sealed class PlanStepFields
{
    public string? Tier { get; private set; }

    public string? ParallelGroup { get; private set; }

    public string? Check { get; private set; }

    public string? Rescue { get; private set; }

    public string? Review { get; private set; }

    public string[] Files { get; private set; } = [];

    public int[]? DependsOn { get; private set; }

    public int? Retries { get; private set; }

    // The field's name is lower case with its spaces removed, as the field lines are read.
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
