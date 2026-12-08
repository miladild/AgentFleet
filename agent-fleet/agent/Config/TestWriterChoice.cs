namespace AgentFleet;

/// <summary>The kinds of test writer plan.testWriterNode can name.</summary>
internal enum TestWriterKind
{
    /// <summary>The hub when hub use is allowed, else another heavy-tier node, else the step's own model.</summary>
    Auto,

    /// <summary>Always the step's own model, as for any other step.</summary>
    Step,

    /// <summary>One named node.</summary>
    Node,
}

/// <summary>
/// Who writes the tests step of a tests-first plan, read from plan.testWriterNode, and where that choice came from: the setting, or
/// <see cref="FleetPlanConfig.DefaultTestWriter"/> when the setting is not there.
/// </summary>
/// <param name="Kind">Automatic, the step's own model, or a named node.</param>
/// <param name="Node">The node's name when <paramref name="Kind"/> is Node, else null.</param>
/// <param name="Source">"setting" when plan.testWriterNode names the writer, "default" when it is not set.</param>
internal sealed record TestWriterChoice(TestWriterKind Kind, string? Node, string Source)
{
    /// <summary>The word for the automatic writer.</summary>
    public const string AutoWord = "auto";

    /// <summary>The word for the step's own model.</summary>
    public const string StepWord = "step";

    /// <summary>The source of a choice the config makes.</summary>
    public const string SettingSource = "setting";

    /// <summary>The source of a choice the config leaves to the default.</summary>
    public const string DefaultSource = "default";

    /// <summary>The choice as the config spells it: "auto", "step" or the node's name.</summary>
    public string Value => Kind switch
    {
        TestWriterKind.Auto => AutoWord,
        TestWriterKind.Step => StepWord,
        _ => Node!,
    };

    /// <summary>The choice for the run log, e.g. "auto (default)" or "writer (setting)".</summary>
    public string Describe() => $"{Value} ({Source})";

    /// <summary>Whether a value is one of the reserved words rather than a node name.</summary>
    public static bool IsWord(string? value) =>
        string.Equals(value?.Trim(), AutoWord, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(value?.Trim(), StepWord, StringComparison.OrdinalIgnoreCase);

    /// <summary>The choice plan.testWriterNode makes; null, empty or missing falls back to <see cref="FleetPlanConfig.DefaultTestWriter"/>.</summary>
    public static TestWriterChoice Resolve(string? setting) =>
        string.IsNullOrWhiteSpace(setting)
            ? Parse(FleetPlanConfig.DefaultTestWriter, DefaultSource)
            : Parse(setting, SettingSource);

    private static TestWriterChoice Parse(string value, string source)
    {
        string trimmed = value.Trim();
        if (string.Equals(trimmed, AutoWord, StringComparison.OrdinalIgnoreCase)) return new TestWriterChoice(TestWriterKind.Auto, null, source);
        if (string.Equals(trimmed, StepWord, StringComparison.OrdinalIgnoreCase)) return new TestWriterChoice(TestWriterKind.Step, null, source);
        return new TestWriterChoice(TestWriterKind.Node, trimmed, source);
    }
}
