using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>Parses, checks and runs command tools.</summary>
internal static partial class CustomToolRunner
{
    /// <summary>The time limit, in seconds, for a command tool that does not set one.</summary>
    public const int DefaultTimeoutSeconds = 120;

    /// <summary>The longest time limit, in seconds, a command tool may set.</summary>
    public const int MaxTimeoutSeconds = CustomToolSpec.MaxTimeoutSeconds;
    private const int MaxValueLength = 4000;
    private const int MaxOutputCharacters = 30_000;

    /// <summary>Splits a command line the way the web UI does: spaces separate, "double quotes" keep text together.</summary>
    public static IReadOnlyList<string> Tokenize(string commandLine) => CustomToolSpec.Tokenize(commandLine);

    /// <summary>The distinct parameter names written as {name} in the text, in the order they first appear.</summary>
    public static IReadOnlyList<string> Placeholders(string? text) => CustomToolSpec.Placeholders(text);

    /// <summary>Throws InvalidOperationException saying what is wrong, in words for the Config panel.</summary>
    public static void Validate(string name, FleetCustomToolConfig tool) => CustomToolSpec.Validate(name, tool);

    /// <summary>The JSON schema the model sees: one string property per parameter.</summary>
    public static JsonElement Schema(FleetCustomToolConfig tool)
    {
        var properties = new JsonObject();
        var required = new JsonArray();
        foreach (FleetCustomToolParameter parameter in tool.Parameters ?? [])
        {
            properties[parameter.Name] = new JsonObject
            {
                ["type"] = "string",
                ["description"] = string.IsNullOrWhiteSpace(parameter.Description) ? parameter.Name : parameter.Description
            };
            if (parameter.Required)
            {
                required.Add(parameter.Name);
            }
        }

        var schema = new JsonObject { ["type"] = "object", ["properties"] = properties };
        if (required.Count > 0)
        {
            schema["required"] = required;
        }

        return JsonSerializer.SerializeToElement(schema);
    }

    /// <summary>Turns one argument value from the model into the text that fills a placeholder; null when there is no value.</summary>
    public static string? ValueOf(object? value) => value switch
    {
        null => null,
        string text => text,
        JsonElement { ValueKind: JsonValueKind.String } element => element.GetString(),
        JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined } => null,
        JsonElement element => element.GetRawText(),
        _ => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)
    };
}
