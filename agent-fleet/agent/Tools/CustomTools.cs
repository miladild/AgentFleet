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
    public const int MaxTimeoutSeconds = 600;
    private const int MaxValueLength = 4000;
    private const int MaxOutputCharacters = 30_000;

    [GeneratedRegex("^[a-z][a-z0-9_]{1,47}$")]
    private static partial Regex NamePattern();

    [GeneratedRegex(@"\{([A-Za-z_][A-Za-z0-9_]{0,40})\}")]
    private static partial Regex PlaceholderPattern();

    [GeneratedRegex("\"[^\"]*\"|\\S+")]
    private static partial Regex TokenPattern();

    /// <summary>Splits a command line the way the web UI does: spaces separate, "double quotes" keep text together.</summary>
    public static IReadOnlyList<string> Tokenize(string commandLine) =>
        TokenPattern().Matches(commandLine ?? string.Empty)
            .Select(match => match.Value.Length >= 2 && match.Value.StartsWith('"') && match.Value.EndsWith('"') ? match.Value[1..^1] : match.Value)
            .ToList();

    /// <summary>The distinct parameter names written as {name} in the text, in the order they first appear.</summary>
    public static IReadOnlyList<string> Placeholders(string? text) =>
        text is null ? [] : PlaceholderPattern().Matches(text).Select(match => match.Groups[1].Value).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>Throws InvalidOperationException saying what is wrong, in words for the Config panel.</summary>
    public static void Validate(string name, FleetCustomToolConfig tool)
    {
        if (!NamePattern().IsMatch(name))
        {
            throw new InvalidOperationException(
                $"Tool name '{name}' is invalid: use 2 to 48 lowercase letters, digits or underscores, starting with a letter, for example run_tests.");
        }

        if (string.IsNullOrWhiteSpace(tool.Description))
        {
            throw new InvalidOperationException($"Tool '{name}' needs a description: it is how the model knows when to use it.");
        }

        IReadOnlyList<string> tokens = Tokenize(tool.Command);
        ValidateProgram(name, tokens);
        HashSet<string> declared = DeclaredParameters(name, tool);
        ValidatePlaceholders(name, tool, declared);

        if (tool.TimeoutSeconds is < 1 or > MaxTimeoutSeconds)
        {
            throw new InvalidOperationException($"Tool '{name}': the time limit must be between 1 and {MaxTimeoutSeconds} seconds.");
        }
    }

    private static void ValidateProgram(string name, IReadOnlyList<string> tokens)
    {
        if (tokens.Count == 0)
        {
            throw new InvalidOperationException($"Tool '{name}' needs a command, for example: dotnet test {{project}}");
        }

        if (Placeholders(tokens[0]).Count > 0)
        {
            throw new InvalidOperationException($"Tool '{name}': the program ({tokens[0]}) must be fixed. Placeholders can only fill in its arguments.");
        }
    }

    private static HashSet<string> DeclaredParameters(string name, FleetCustomToolConfig tool)
    {
        var declared = new HashSet<string>(StringComparer.Ordinal);
        foreach (FleetCustomToolParameter parameter in tool.Parameters ?? [])
        {
            if (!declared.Add(parameter.Name))
            {
                throw new InvalidOperationException($"Tool '{name}' lists the parameter '{parameter.Name}' twice.");
            }
        }

        return declared;
    }

    private static void ValidatePlaceholders(string name, FleetCustomToolConfig tool, HashSet<string> declared)
    {
        var used = Placeholders(tool.Command).Concat(Placeholders(tool.WorkingDirectory)).ToHashSet(StringComparer.Ordinal);
        if (used.FirstOrDefault(placeholder => !declared.Contains(placeholder)) is { } missing)
        {
            throw new InvalidOperationException($"Tool '{name}' uses {{{missing}}} but has no parameter called {missing}.");
        }

        if (declared.FirstOrDefault(parameter => !used.Contains(parameter)) is { } unused)
        {
            throw new InvalidOperationException($"Tool '{name}' has a parameter '{unused}' that the command does not use. Put {{{unused}}} where it goes.");
        }
    }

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
