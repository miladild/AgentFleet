using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>Reads the arguments a model sends for a plan: lists, requirements, steps, files and placeholder text.</summary>
internal static partial class PlanArguments
{
    private static readonly string[] RequirementFields = ["text", "description", "requirement", "statement", "title", "name"];

    /// <summary>
    /// Reads a list of text from whatever the model sent: an array, one string with items on separate lines or split by
    /// semicolons, or an object. Placeholders like "None" are dropped so they do not show up as an assumption or risk.
    /// </summary>
    internal static List<string> ToStringList(JsonElement? value)
    {
        var items = new List<string>();
        if (value is not { } element)
        {
            return items;
        }

        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                // Some models send an array as a string of JSON text.
                if (TryParseJsonText(element.GetString(), out JsonElement parsed))
                {
                    return ToStringList(parsed);
                }

                items.AddRange(SplitItems(element.GetString()));
                break;
            case JsonValueKind.Array:
                foreach (JsonElement item in element.EnumerateArray())
                {
                    string? text = item.ValueKind == JsonValueKind.String ? item.GetString() : item.ToString();
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        items.Add(text.Trim());
                    }
                }

                break;
            case JsonValueKind.Object:
                items.Add(element.ToString());
                break;
        }

        return [.. items.Where(item => !IsPlaceholder(item))];
    }

    /// <summary>
    /// Reads the requirement list: strings, or objects with a text or description field; one string holding JSON; or one object.
    /// Ids the model sends are ignored, because the store numbers the list. Blank entries are kept, so the review can refuse them.
    /// </summary>
    internal static List<string> ToRequirementTexts(JsonElement? value)
    {
        var texts = new List<string>();
        if (value is not { } element)
        {
            return texts;
        }

        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                if (TryParseJsonText(element.GetString(), out JsonElement parsed))
                {
                    return ToRequirementTexts(parsed);
                }

                texts.AddRange(SplitItems(element.GetString()));
                break;
            case JsonValueKind.Array:
                foreach (JsonElement item in element.EnumerateArray())
                {
                    texts.Add(RequirementText(item));
                }

                break;
            case JsonValueKind.Object:
                texts.Add(RequirementText(element));
                break;
        }

        // A requirement that is only a placeholder is dropped; one that starts with "None of" is a requirement. A line break
        // would split the item in the markdown export and the prompt, so it becomes a space.
        return [.. texts.Where(text => string.IsNullOrWhiteSpace(text) || !IsWholePlaceholder(text)).Select(text => text.ReplaceLineEndings(" ").Trim())];
    }

    // The text of one requirement: a string, or an object whose text is in a known field or else in its first string field
    // other than an id. A model names that field in many ways, and a requirement it wrote must not be refused as empty.
    private static string RequirementText(JsonElement item)
    {
        if (item.ValueKind == JsonValueKind.String)
        {
            return item.GetString() ?? string.Empty;
        }

        if (item.ValueKind != JsonValueKind.Object)
        {
            return string.Empty;
        }

        foreach (string field in RequirementFields)
        {
            if (item.TryGetProperty(field, out JsonElement value) && value.ValueKind == JsonValueKind.String)
            {
                return value.GetString() ?? string.Empty;
            }
        }

        foreach (JsonProperty property in item.EnumerateObject())
        {
            if (!string.Equals(property.Name, "id", StringComparison.OrdinalIgnoreCase) && property.Value.ValueKind == JsonValueKind.String)
            {
                return property.Value.GetString() ?? string.Empty;
            }
        }

        return string.Empty;
    }

    /// <summary>Reads the steps as objects (the documented shape), as plain strings, or as one numbered text block.</summary>
    internal static List<PlanStepInput> ToSteps(JsonElement? value)
    {
        if (value is not { } element)
        {
            return [];
        }

        // Measured on the fleet's own model: it sent `steps` as a string holding the JSON array,
        // which split line by line turns into a "step" per bracket and quote. Parse the text; and
        // if it is clearly meant as JSON but does not parse, report no steps so the model is told
        // the expected shape instead of a plan being saved with garbage in it.
        if (element.ValueKind == JsonValueKind.String)
        {
            string? text = element.GetString();
            if (TryParseJsonText(text, out JsonElement parsed))
            {
                return ToSteps(parsed);
            }

            if (LooksLikeJson(text))
            {
                return [];
            }
        }

        return StepsFrom(EntriesOf(element));
    }

    private static IEnumerable<JsonElement> EntriesOf(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Array => element.EnumerateArray().ToList(),
        JsonValueKind.String => [.. SplitItems(element.GetString()).Select(line => JsonSerializer.SerializeToElement(line))],
        JsonValueKind.Object => [element],
        _ => []
    };

    private static List<PlanStepInput> StepsFrom(IEnumerable<JsonElement> entries) =>
        [.. entries.Select(StepFromEntry).OfType<PlanStepInput>()];

    private static PlanStepInput? StepFromEntry(JsonElement entry) => entry.ValueKind switch
    {
        JsonValueKind.Object => StepFromObject(entry),
        JsonValueKind.String => StepFromText(entry.GetString()),
        _ => null
    };

    private static bool LooksLikeJson(string? text) =>
        !string.IsNullOrWhiteSpace(text) && text.TrimStart() is ['[' or '{', ..];

    private static bool TryParseJsonText(string? text, out JsonElement parsed)
    {
        parsed = default;
        if (!LooksLikeJson(text))
        {
            return false;
        }

        try
        {
            using (JsonDocument document = JsonDocument.Parse(text!))
            {
                parsed = document.RootElement.Clone();
            }

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static PlanStepInput? StepFromText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        // The title is the first sentence or clause. A bare '.' is not a boundary: it is inside
        // file names like ratelimit.js.
        string trimmed = text.Trim();
        Match boundary = TitleBoundary().Match(trimmed);
        string title = boundary.Success && boundary.Index is > 0 and <= 90
            ? trimmed[..boundary.Index]
            : trimmed.Length <= 90 ? trimmed : trimmed[..90].TrimEnd() + "...";
        return new PlanStepInput(title.Trim(), trimmed);
    }

    private static PlanStepInput? StepFromObject(JsonElement step)
    {
        string? title = Field(step, "title", "name", "step", "summary");
        string? detail = Field(step, "detail", "details", "description", "what", "action");
        if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(detail))
        {
            return null;
        }

        title = string.IsNullOrWhiteSpace(title) ? StepFromText(detail)!.Title : title;
        return new PlanStepInput(
            title.Trim(),
            detail?.Trim() ?? string.Empty,
            SplitFiles(Raw(step, "files", "file", "paths")),
            Field(step, "verify", "verification", "check", "test", "command"),
            Field(step, "tier", "complexity"),
            Field(step, "parallelGroup", "parallel_group"),
            BooleanField(step, "retrySafe", "retry_safe"),
            StepNumbers(Raw(step, "dependsOn", "depends_on", "dependencies", "depends")),
            Retries: int.TryParse(Field(step, "retries"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int retries) ? retries : null,
            Rescue: Field(step, "rescue"),
            Review: Field(step, "review"),
            Kind: Field(step, "kind"));
    }

    // [1, 3], "1, 3" and ["step 1", "Step 3"] all name steps 1 and 3; nothing named means the chain.
    private static int[]? StepNumbers(JsonElement? value)
    {
        if (value is not { } element)
        {
            return null;
        }

        IEnumerable<string> parts = element.ValueKind switch
        {
            JsonValueKind.Array => element.EnumerateArray().Select(item => item.ToString()),
            JsonValueKind.String or JsonValueKind.Number => [element.ToString()],
            _ => []
        };
        int[] numbers = [.. parts.SelectMany(PlanGraph.ParseStepNumbers).Distinct()];
        return numbers.Length > 0 ? numbers : null;
    }

    private static bool BooleanField(JsonElement obj, params string[] names) =>
        Raw(obj, names) is { } raw &&
        (raw.ValueKind == JsonValueKind.True || raw.ValueKind == JsonValueKind.String &&
            bool.TryParse(raw.GetString(), out bool value) && value);

    private static JsonElement? Raw(JsonElement obj, params string[] names)
    {
        foreach (JsonProperty property in obj.EnumerateObject())
        {
            if (names.Contains(property.Name, StringComparer.OrdinalIgnoreCase))
            {
                return property.Value;
            }
        }

        return null;
    }

    private static string? Field(JsonElement obj, params string[] names) =>
        Raw(obj, names) is { } value
            ? value.ValueKind == JsonValueKind.String ? value.GetString() : value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? null : value.ToString()
            : null;

    private static string[] SplitFiles(JsonElement? value) =>
        value is not { } element
            ? []
            : element.ValueKind == JsonValueKind.Array
                ? [.. element.EnumerateArray().Select(item => item.ToString().Trim()).Where(item => item.Length > 0)]
                : element.ValueKind == JsonValueKind.String
                    ? (element.GetString() ?? string.Empty).Split([',', '\n', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                    : [];

    // "1. do x\n2. do y", "- a\n- b" and "a; b" all become separate items.
    private static IEnumerable<string> SplitItems(string? text) =>
        (text ?? string.Empty)
            .Split(['\n', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(line => LeadingBullet().Replace(line, string.Empty).Trim())
            .Where(line => line.Length > 0);

    private static bool IsPlaceholder(string item)
    {
        string text = item.Trim().TrimEnd('.').ToLowerInvariant();
        return IsWholePlaceholder(item) || text.StartsWith("none", StringComparison.Ordinal);
    }

    // The placeholders that are the whole item. "None of the inputs may be mutated" is a requirement, not a placeholder.
    private static bool IsWholePlaceholder(string item) =>
        item.Trim().TrimEnd('.').ToLowerInvariant() is "" or "-" or "n/a" or "na" or "no" or "nothing" or "null" or "none";

    [GeneratedRegex(@"^\s*(?:[-*•]|\d+[.)])\s+")]
    private static partial Regex LeadingBullet();

    [GeneratedRegex(@"[.!?:](?=\s)|\n")]
    private static partial Regex TitleBoundary();
}
