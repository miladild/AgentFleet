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

    [GeneratedRegex(@"\b(?:jest|mocha|vitest)\b", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex OtherRunnerCommand();

    private static readonly string[] Bundlers =
        ["vite", "webpack", "parcel", "parcel-bundler", "rollup", "esbuild", "browserify", "snowpack", "@rspack/core", "@rsbuild/core"];

    [GeneratedRegex(@"\b(?:vite|webpack|parcel|rollup|esbuild|browserify|snowpack|rspack|rsbuild)\b", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex BundlerCommand();

    /// <summary>True when the project's package.json names a bundler, so a page may be served in another form than its source.</summary>
    /// <param name="workingDirectory">The project folder.</param>
    internal static bool UsesBundler(string workingDirectory) =>
        ListsTool(Path.Combine(workingDirectory, "package.json"), Bundlers, BundlerCommand());

    /// <summary>
    /// True when the check command runs the node test runner and the project's package.json lists no other test framework. A package
    /// file that lists jest, mocha or vitest (as a dependency or in a script) decides against it; without that signal only the check
    /// command counts, and a command that does not use the node runner is not taken for it. A check that is only "npm test" (or the
    /// pnpm or yarn form) is judged by the package file's test script instead.
    /// </summary>
    /// <param name="workingDirectory">The project folder, or null when there is none.</param>
    /// <param name="checkCommand">The step's check command, or null.</param>
    internal static bool UsesNodeRunner(string? workingDirectory, string? checkCommand)
    {
        if (!string.IsNullOrWhiteSpace(workingDirectory) && ListsTool(Path.Combine(workingDirectory, "package.json"), OtherRunners, OtherRunnerCommand()))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(checkCommand))
        {
            return false;
        }

        if (NodeRunnerCommand().IsMatch(checkCommand))
        {
            return true;
        }

        return PackageTestCommand().IsMatch(checkCommand) && !string.IsNullOrWhiteSpace(workingDirectory) &&
               NodeRunnerScript(ReadTestScript(Path.Combine(workingDirectory, "package.json")));
    }

    // "limits.test.ts", "limits-test.js", "test-limits.mjs": not a script that only lies in the test folder, such as a fixture.
    [GeneratedRegex(@"(?:[._-]test\.[cm]?[jt]sx?|(?:^|/)test-[^/]*)$", RegexOptions.CultureInvariant)]
    private static partial Regex NamedLikeATest();

    /// <summary>True when node's test runner surely runs the file itself: it is named like a test, or the check command names it.</summary>
    /// <param name="checkCommand">The step's check command, or null.</param>
    /// <param name="path">The file's path inside the project folder, with forward slashes.</param>
    internal static bool RunsFile(string? checkCommand, string path) =>
        NamedLikeATest().IsMatch(path) || checkCommand?.Replace('\\', '/').Contains(path, StringComparison.Ordinal) == true;

    /// <summary>
    /// True when node loads a script as an ES module: its name says so (.mjs, .mts), or the nearest package.json has "type": "module".
    /// </summary>
    /// <param name="workingDirectory">The project folder, or null when there is none.</param>
    /// <param name="path">The script's path inside the project folder.</param>
    internal static bool IsModule(string? workingDirectory, string path)
    {
        string extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is ".mjs" or ".mts")
        {
            return true;
        }

        if (extension is not (".js" or ".ts" or ".jsx" or ".tsx") || string.IsNullOrWhiteSpace(workingDirectory))
        {
            return false;
        }

        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workingDirectory));
        for (string? folder = Path.GetDirectoryName(Path.GetFullPath(Path.Combine(root, path)));
             folder is not null && folder.StartsWith(root, PathComparison.Comparison);
             folder = Path.GetDirectoryName(folder))
        {
            string packageFile = Path.Combine(folder, "package.json");
            if (File.Exists(packageFile))
            {
                return ReadPackageText(packageFile, "type") == "module";
            }
        }

        return false;
    }

    // "npm test", "npm run test", "pnpm test", "yarn test" (alone or at the end of a chain): the real command is in package.json.
    [GeneratedRegex(@"(?:^|&&|;|\|\|)\s*(?:npm|pnpm|yarn)\s+(?:run\s+)?test\b", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex PackageTestCommand();

    private static bool NodeRunnerScript(string? script)
    {
        try
        {
            return !string.IsNullOrWhiteSpace(script) && NodeRunnerCommand().IsMatch(script);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    private static string? ReadTestScript(string packageFile) => ReadPackageText(packageFile, "scripts", "test");

    // The text at a path of property names in a package file; null when the file cannot be read or has no text there.
    private static string? ReadPackageText(string packageFile, params string[] names)
    {
        try
        {
            if (!File.Exists(packageFile))
            {
                return null;
            }

            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(packageFile));
            JsonElement element = document.RootElement;
            foreach (string name in names)
            {
                if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out element))
                {
                    return null;
                }
            }

            return element.ValueKind == JsonValueKind.String ? element.GetString() : null;
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // Whether a package file has one of the packages as a dependency, or runs the command in a script.
    private static bool ListsTool(string packageFile, string[] packageNames, Regex command)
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
                    packages.EnumerateObject().Any(package => packageNames.Contains(package.Name, StringComparer.OrdinalIgnoreCase)))
                {
                    return true;
                }
            }

            return document.RootElement.TryGetProperty("scripts", out JsonElement scripts) && scripts.ValueKind == JsonValueKind.Object &&
                scripts.EnumerateObject().Any(script => script.Value.ValueKind == JsonValueKind.String &&
                    command.IsMatch(script.Value.GetString()!));
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException or RegexMatchTimeoutException)
        {
            return false;
        }
    }
}
