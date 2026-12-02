using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// Builds the project hints the model sees first: the make targets, the opening of the README and a summary of
/// package.json.
/// </summary>
internal static partial class ProjectTools
{
    // What the project files say about building and testing, in the order worth reading.
    private static List<string> BuildHints(string root)
    {
        var hints = new List<string>();
        foreach ((string pattern, string how) in ProjectFiles)
        {
            string[] found = SafeFiles(root, pattern);
            if (found.Length > 0)
            {
                hints.Add($"- {string.Join(", ", found.Take(3).Select(Path.GetFileName))}: {how}");
            }
        }

        string packageJson = Path.Combine(root, "package.json");
        if (File.Exists(packageJson))
        {
            hints.Insert(0, $"- package.json: {DescribePackageJson(packageJson)}");
        }

        string makefile = Path.Combine(root, "Makefile");
        if (File.Exists(makefile))
        {
            hints.Add(MakefileHint(makefile));
        }

        return hints;
    }

    private static string MakefileHint(string makefile)
    {
        string[] targets = SafeReadLines(makefile)
            .Select(line => MakeTargetPattern().Match(line))
            .Where(match => match.Success && !match.Groups[1].Value.StartsWith('.'))
            .Select(match => match.Groups[1].Value).Distinct().Take(12).ToArray();
        return $"- Makefile: make {(targets.Length > 0 ? string.Join(", make ", targets) : "(no targets found)")}";
    }

    // The first few non-blank lines of the readme, cut to 500 characters, as a paragraph that follows the hints.
    private static string ReadmeIntro(string readme)
    {
        string intro = string.Join(' ', SafeReadLines(readme).Where(line => !string.IsNullOrWhiteSpace(line)).Take(6)).Trim();
        return $"\n\n{Path.GetFileName(readme)} begins: {(intro.Length > 500 ? intro[..500] + "..." : intro)}";
    }

    private static string DescribePackageJson(string path)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            string manager = File.Exists(Path.Combine(Path.GetDirectoryName(path)!, "pnpm-lock.yaml")) ? "pnpm"
                : File.Exists(Path.Combine(Path.GetDirectoryName(path)!, "yarn.lock")) ? "yarn" : "npm";
            if (document.RootElement.TryGetProperty("scripts", out JsonElement scripts) && scripts.ValueKind == JsonValueKind.Object)
            {
                string[] names = scripts.EnumerateObject().Select(script => script.Name).Take(15).ToArray();
                return names.Length > 0
                    ? $"{manager} install, then {manager} run <script>; scripts: {string.Join(", ", names)}"
                    : $"{manager} install (no scripts)";
            }

            return $"{manager} install (no scripts)";
        }
        catch (Exception exception) when (FileErrors.IsExpectedOrJson(exception))
        {
            return "present but not readable as JSON";
        }
    }

    private static string[] SafeFiles(string root, string pattern)
    {
        try
        {
            return Directory.GetFiles(root, pattern);
        }
        catch (Exception exception) when (FileErrors.IsExpected(exception))
        {
            return [];
        }
    }

    private static string[] SafeReadLines(string path)
    {
        try
        {
            return File.ReadLines(path).Take(200).ToArray();
        }
        catch (Exception exception) when (FileErrors.IsExpected(exception))
        {
            return [];
        }
    }

    [GeneratedRegex(@"^([A-Za-z0-9_.-]+)\s*:(?!=)")]
    private static partial Regex MakeTargetPattern();
}
