using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// Whether a project's tests run on the built-in node test runner, so that advice about test functions (import them from node:test)
/// is not given to a project that uses jest, mocha or vitest.
/// </summary>
internal static partial class TestRunnerKind
{
    // "node --test", "node --import tsx --test test/a.test.ts", "tsx --test", or any mention of node:test.
    [GeneratedRegex(@"node:test|\bnode\b[^&|;]*--test\b|\btsx\b[^&|;]*--test\b", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex NodeRunnerCommand();

    private static readonly string[] OtherRunners = ["jest", "mocha", "vitest", "@types/jest", "@types/mocha", "ts-jest"];

    /// <summary>
    /// True when the check command runs the node test runner and the project's package.json lists no other test framework. A package
    /// file that lists jest, mocha or vitest (as a dependency or in a script) decides against it; without that signal only the check
    /// command counts, and a command that does not use the node runner is not taken for it.
    /// </summary>
    /// <param name="workingDirectory">The project folder, or null when there is none.</param>
    /// <param name="checkCommand">The step's check command, or null.</param>
    internal static bool UsesNodeRunner(string? workingDirectory, string? checkCommand)
    {
        if (!string.IsNullOrWhiteSpace(workingDirectory) && ListsOtherRunner(Path.Combine(workingDirectory, "package.json")))
        {
            return false;
        }

        return !string.IsNullOrWhiteSpace(checkCommand) && NodeRunnerCommand().IsMatch(checkCommand);
    }

    private static bool ListsOtherRunner(string packageFile)
    {
        try
        {
            if (!File.Exists(packageFile))
            {
                return false;
            }

            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(packageFile));
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            foreach (string section in new[] { "dependencies", "devDependencies" })
            {
                if (document.RootElement.TryGetProperty(section, out JsonElement packages) && packages.ValueKind == JsonValueKind.Object &&
                    packages.EnumerateObject().Any(package => OtherRunners.Contains(package.Name, StringComparer.OrdinalIgnoreCase)))
                {
                    return true;
                }
            }

            return document.RootElement.TryGetProperty("scripts", out JsonElement scripts) && scripts.ValueKind == JsonValueKind.Object &&
                scripts.EnumerateObject().Any(script => script.Value.ValueKind == JsonValueKind.String &&
                    Regex.IsMatch(script.Value.GetString()!, @"\b(?:jest|mocha|vitest)\b", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)));
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException or RegexMatchTimeoutException)
        {
            return false;
        }
    }
}
