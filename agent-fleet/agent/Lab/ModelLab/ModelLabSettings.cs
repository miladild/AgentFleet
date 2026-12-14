using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace AgentFleet;

/// <summary>
/// One setting the model lab can change: its Ollama name, its kind, its allowed range, whether Fleet's plan runs
/// let it take effect, and a short plain reason.
/// </summary>
/// <param name="Name">The Ollama parameter name, or "system" for the system prompt.</param>
/// <param name="Kind">number, integer, text or list (see <see cref="ModelLabSettings"/>).</param>
/// <param name="AffectsPlanRuns">True when a plan run that uses this model picks the value up.</param>
/// <param name="Note">Why the setting does or does not reach plan runs, in plain words.</param>
/// <param name="Minimum">The smallest allowed value, for number and integer settings.</param>
/// <param name="Maximum">The largest allowed value, for number and integer settings.</param>
/// <param name="MaxItems">The most entries a list setting may have.</param>
/// <param name="MaxLength">The longest entry a list setting may have.</param>
internal sealed record ModelLabSetting(
    string Name,
    string Kind,
    bool AffectsPlanRuns,
    string Note,
    double? Minimum = null,
    double? Maximum = null,
    int? MaxItems = null,
    int? MaxLength = null);

/// <summary>
/// The settings table of the model lab, and the checks that a requested parameter set must pass. It is the one place that says
/// which settings exist and whether Fleet's own requests override them. Fleet sends num_ctx and its own instructions on every
/// request, and MaxOutputTokens (which becomes num_predict) on every request, so those three do not reach plan runs.
/// Temperature is set only by the routing call; plan workers send no temperature, top-p, top-k, min-p, repeat penalty, seed or
/// stop, so those values reach them.
/// </summary>
internal static class ModelLabSettings
{
    /// <summary>The kind of a decimal setting such as temperature.</summary>
    public const string NumberKind = "number";

    /// <summary>The kind of a whole-number setting such as top_k.</summary>
    public const string IntegerKind = "integer";

    /// <summary>The kind of a text setting: the system prompt, which has its own field rather than the parameters.</summary>
    public const string TextKind = "text";

    /// <summary>The kind of a list of text entries: the stop sequences.</summary>
    public const string ListKind = "list";

    /// <summary>The name of the system prompt setting. It is set with the system field, never inside parameters.</summary>
    public const string SystemName = "system";

    /// <summary>The longest system prompt a variant may carry, in characters.</summary>
    public const int MaxSystemLength = 8000;

    /// <summary>The settings in the order the page lists them.</summary>
    public static readonly IReadOnlyList<ModelLabSetting> All =
    [
        new("temperature", NumberKind, true, "Plan workers send no temperature, so this value is what they use. Only the routing call sets its own.", 0, 2),
        new("top_p", NumberKind, true, "Plan workers send no top-p, so this value applies to them.", 0, 1),
        new("top_k", IntegerKind, true, "Plan workers send no top-k, so this value applies to them.", 0, 1000),
        new("min_p", NumberKind, true, "Plan workers send no min-p, so this value applies to them.", 0, 1),
        new("repeat_penalty", NumberKind, true, "Plan workers send no repeat penalty, so this value applies to them.", 0, 2),
        new("seed", IntegerKind, true, "Plan workers send no seed, so this value applies to them.", 0, int.MaxValue),
        new("stop", ListKind, true, "Plan workers send no stop sequences, so these apply to them.", MaxItems: 8, MaxLength: 100),
        new("num_predict", IntegerKind, false, "Fleet sends its own output limit on every request, which overrides this.", -2, 131072),
        new("num_ctx", IntegerKind, false, "Fleet sends its own context size on every request, which overrides this.", 512, 262144),
        new(SystemName, TextKind, false, "Fleet sends its own instructions with every request, which take the place of a system prompt."),
    ];

    /// <summary>Finds a setting by its Ollama name, or null when the table has none of that name.</summary>
    public static ModelLabSetting? Find(string name) =>
        All.FirstOrDefault(setting => string.Equals(setting.Name, name, StringComparison.Ordinal));

    /// <summary>
    /// Checks a requested parameter set. Each name must be in the table (other than system, which has its own field), and each
    /// value must have the setting's kind and lie in its range. On failure, <paramref name="error"/> says what is wrong.
    /// </summary>
    public static bool TryValidateParameters(IReadOnlyDictionary<string, JsonElement> parameters, [NotNullWhen(false)] out string? error)
    {
        foreach ((string name, JsonElement value) in parameters)
        {
            if (name == SystemName)
            {
                error = "system is set with its own field, not inside parameters.";
                return false;
            }

            ModelLabSetting? setting = Find(name);
            if (setting is null)
            {
                error = $"'{name}' is not a setting the model lab can change.";
                return false;
            }

            if (!IsValidValue(setting, value, out error))
            {
                return false;
            }
        }

        error = null;
        return true;
    }

    private static bool IsValidValue(ModelLabSetting setting, JsonElement value, [NotNullWhen(false)] out string? error)
    {
        error = null;
        switch (setting.Kind)
        {
            case NumberKind:
                if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out double number) || !InRange(number, setting))
                {
                    error = RangeMessage(setting);
                    return false;
                }

                return true;

            case IntegerKind:
                if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out long whole) || !InRange(whole, setting))
                {
                    error = RangeMessage(setting);
                    return false;
                }

                return true;

            case ListKind:
                if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() > setting.MaxItems)
                {
                    error = $"{setting.Name} must be a list of at most {setting.MaxItems} entries.";
                    return false;
                }

                foreach (JsonElement item in value.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.String || item.GetString() is not { Length: > 0 } text || text.Length > setting.MaxLength)
                    {
                        error = $"each {setting.Name} entry must be text of 1 to {setting.MaxLength} characters.";
                        return false;
                    }
                }

                return true;

            default:
                error = $"{setting.Name} cannot be set here.";
                return false;
        }
    }

    private static bool InRange(double number, ModelLabSetting setting) =>
        double.IsFinite(number) && number >= setting.Minimum && number <= setting.Maximum;

    private static string RangeMessage(ModelLabSetting setting) =>
        $"{setting.Name} must be a {(setting.Kind == IntegerKind ? "whole number" : "number")} from {setting.Minimum} to {setting.Maximum}.";
}
