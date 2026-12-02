namespace AgentFleet;

/// <summary>Builds the style rules (caveman and ponytail, each at lite, full or ultra) that a machine's config adds to a model call.</summary>
internal static class AgentStylePrompt
{
    /// <summary>The level that adds no rule. A blank setting means this level.</summary>
    public const string Off = "off";
    private static readonly HashSet<string> Levels = new(StringComparer.Ordinal) { Off, "lite", "full", "ultra" };

    /// <summary>Trims and lower-cases a style level, and treats a blank value as off.</summary>
    public static string Normalize(string? value) => string.IsNullOrWhiteSpace(value) ? Off : value.Trim().ToLowerInvariant();

    /// <summary>Says whether a style level is one the config accepts.</summary>
    public static bool IsValid(string? value) => value is not null && Levels.Contains(value);

    /// <summary>The rule text for each style and level. A level that is not listed adds no rule.</summary>
    private static readonly Dictionary<(string Kind, string Level), string> Rules = new()
    {
        [("caveman", "lite")] = "Caveman lite: answer directly and remove filler, while keeping normal grammar and every useful detail.",
        [("caveman", "full")] = "Caveman full: use very concise language and short sentences. Drop filler and articles only when meaning stays clear. Keep technical detail, negation, and safety conditions.",
        [("caveman", "ultra")] = "Caveman ultra: use the fewest clear words. Never omit a fact, negation, qualifier, safety condition, or technical distinction. Do not abbreviate technical terms. Leave code, commands, identifiers, and quoted errors unchanged.",
        [("ponytail", "lite")] = "Ponytail lite: for code tasks, prefer the smallest correct change. Reuse existing code and standard tools; avoid speculative work.",
        [("ponytail", "full")] = "Ponytail full: for code tasks, trace the relevant flow and callers, fix the root cause, and choose the smallest correct change. Prefer existing helpers, standard libraries, and platform features. Avoid unrequested abstractions and dependencies. Keep validation, error handling, security, and every explicit requirement.",
        [("ponytail", "ultra")] = "Ponytail ultra: for code tasks, do only the smallest correct requested change after tracing the root cause. Do not add speculative work, abstractions, or dependencies. Never simplify away validation, error handling, security, or an explicit requirement.",
    };

    /// <summary>The rule text for a machine's styles, or null when neither style is on.</summary>
    public static string? Build(FleetNodeDefinition node)
    {
        var rules = new List<string>();
        AddRule(rules, "caveman", node.Caveman);
        AddRule(rules, "ponytail", node.Ponytail);

        return rules.Count == 0
            ? null
            : "Machine-configured style for this model call. Apply when relevant; preserve the user's request, correctness, and security.\n" + string.Join("\n", rules);
    }

    private static void AddRule(List<string> rules, string kind, string? level)
    {
        if (level is not null && Rules.TryGetValue((kind, level), out string? rule))
        {
            rules.Add(rule);
        }
    }
}
