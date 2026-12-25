using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>A browser script that is not a module, so that an <c>export</c> in it is a syntax error where it is used today.</summary>
/// <param name="Path">The script's path inside the project folder, with forward slashes.</param>
/// <param name="Page">A page that loads it with a plain script tag, or null when only a test shows what it is.</param>
/// <param name="ExampleTest">An existing test that runs the script's text, or null when there is none.</param>
internal sealed record ClassicScript(string Path, string? Page, string? ExampleTest);

/// <summary>
/// Finds tests that import names from a classic browser script. Such a test fails as required, but it can never pass: the script
/// exports nothing, and an export would break the page or the tests that run its text. Anything less than certain is accepted.
/// </summary>
internal static partial class ClassicScripts
{
    // Read from the raw text: a mention that is not code only means that the script is not judged.
    [GeneratedRegex(@"(?m)(?:^|[;}])[ \t]*(?:export|import)\b(?!\s*\()|\bimport\s*\.\s*meta\b")]
    private static partial Regex ModuleSyntax();

    [GeneratedRegex(@"\brunIn\w*Context\s*\(|\bcompileFunction\s*\(|\bnew\s+(?:\w+\.)?(?:Script|Function)\s*\(|(?<![\w$.])(?:Function|eval)\s*\(")]
    private static partial Regex RunsText();

    [GeneratedRegex(@"(?<skipped>//[^\r\n]*|/\*[\s\S]*?\*/|`(?:[^`\\]|\\[\s\S])*`)|'(?:[^'\\\r\n]|\\.)*'|""(?:[^""\\\r\n]|\\.)*""")]
    private static partial Regex CommentTemplateOrString();

    [GeneratedRegex(@"(?m)^[ \t]*import\b(?!\s+type\b)[^""'();]*\bfrom\s*[""'](?<path>[^""'\r\n]+)[""']")]
    private static partial Regex StaticImport();

    // The import, with the variable or the destructuring it is assigned to and the member that is read from it directly.
    [GeneratedRegex(@"(?:(?:(?<name>[\w$]+)|(?<members>\{[^{}]*\}))\s*(?::[^=;]+)?=\s*)?\(?\s*await\s+import\s*\(\s*(?:new\s+URL\s*\(\s*)?" +
        @"[""'](?<path>[^""'\r\n]+)[""'](?:\s*,\s*import\.meta\.url\s*\)(?:\.href)?)?\s*\)(?<members>(?:\s+as\s+[^()]*)?\)\s*(?:\?\.|[.\[]))?")]
    private static partial Regex DynamicImport();

    [GeneratedRegex(@"(?i)<!--[\s\S]*?-->|<script\b(?<attributes>[^>]*)>")]
    private static partial Regex CommentOrScriptTag();

    [GeneratedRegex(@"(?i)(?<![\w-])src\s*=\s*[""']?(?<value>[^""'\s>]+)")]
    private static partial Regex SourceAttribute();

    [GeneratedRegex(@"(?i)(?<![\w-])type\s*=\s*[""']?(?<value>[^""'\s>]+)")]
    private static partial Regex TypeAttribute();

    /// <summary>The classic scripts a new test imports names from. A test that also runs source text itself is left alone.</summary>
    /// <param name="project">The project, read before the step that would change the scripts.</param>
    /// <param name="test">The new test file.</param>
    internal static IEnumerable<ClassicScript> ImportedBy(ClassicScriptProject project, TestFileText test)
    {
        string code = CommentTemplateOrString().Replace(test.Text, found => found.Groups["skipped"].Success ? " " : found.Value);
        if (RunsText().IsMatch(code)) return [];

        string folder = Path.GetDirectoryName(test.Path) ?? string.Empty;
        return PathsOfImportedNames(code)
            .Where(path => path.StartsWith('.'))
            .Select(path => project.Relative(Path.Combine(folder, WithoutQuery(path))))
            .Distinct(PathComparison.Comparer)
            .Select(script => Find(project, script))
            .OfType<ClassicScript>();
    }

    /// <summary>The script as a classic script, or null when it is a module, does not exist, or may still become a module.</summary>
    /// <param name="project">The project to look in.</param>
    /// <param name="script">The script's path inside the project folder.</param>
    internal static ClassicScript? Find(ClassicScriptProject project, string script)
    {
        script = project.Relative(script);
        // In a CommonJS package a script can offer its functions through module.exports and still load in the page.
        if (Path.GetExtension(script) != ".js" || TestPaths.IsTestPath(script) || !TestRunnerKind.IsModule(project.Root, script) ||
            project.Read(script) is not { } text || ModuleSyntax().IsMatch(text) || TestRunnerKind.UsesBundler(project.Root))
        {
            return null;
        }

        var importsIt = new Regex($@"\b(?:import|from)\b[^;\r\n]*[""'][^""'\r\n]*/{Regex.Escape(Path.GetFileName(script))}[""']");
        string? page = null;
        string? example = null;
        foreach (string file in project.Files)
        {
            bool isPage = Path.GetExtension(file).ToLowerInvariant() is ".html" or ".htm";
            bool isTest = TestPaths.IsTestPath(file);
            if (!isPage && !ScriptFile().IsMatch(file) || project.Read(file) is not { } source) continue;

            if (!isTest && importsIt.IsMatch(source)) return null;
            if (isPage && ScriptTagType(project, file, source, script) is { } type)
            {
                if (type.Length > 0 && !type.EndsWith("/javascript", StringComparison.OrdinalIgnoreCase)) return null;
                page ??= file;
            }
            else if (isTest && example is null && RunsText().IsMatch(source) && Names(source, script))
            {
                example = file;
            }
        }

        // A plan that changes the page may turn the script into a module there; a test that runs its text still cannot take an export.
        return example is null && (page is null || project.PlannedFiles.Contains(page)) ? null : new ClassicScript(script, page, example);
    }

    /// <summary>What the model is told about a test that imports names from classic scripts.</summary>
    internal static string Feedback(IReadOnlyList<(string Test, ClassicScript Script)> found) =>
        "these tests can never pass, because they import names from a script that is not a module: " +
        string.Join("; ", found.Select(use => $"{use.Test} imports {use.Script.Path}")) + ". " +
        string.Join(" ", found.Select(use => use.Script).Distinct().Select(Advice));

    /// <summary>Why a classic script cannot be imported, and how a test can reach its code instead.</summary>
    internal static string Advice(ClassicScript script)
    {
        string[] uses = [
            .. script.Page is null ? Array.Empty<string>() : [$"{script.Page} loads it with a plain script tag"],
            .. script.ExampleTest is null ? Array.Empty<string>() : [$"{script.ExampleTest} runs its text"]];
        string how = script.ExampleTest is null ? "with node:vm and simple stand-ins for the page" : $"the way {script.ExampleTest} does";
        return $"{script.Path} is a classic browser script ({string.Join(", ", uses)}), so it cannot have an `export` and a test cannot import names from it. " +
            $"Read its text and run it {how}, or test a pure helper that the next step puts in a new module file of its own, " +
            "loaded with `await import()` inside each test. " + EventAdvice;
    }

    /// <summary>How a test of a browser script can cause an event, which stand-ins that ignore their listeners cannot.</summary>
    internal const string EventAdvice =
        "To test keys, clicks or timers, let the stand-ins keep the listeners that the script adds with addEventListener, call them with a small event " +
        "such as { key: \"ArrowDown\", preventDefault() {} }, and check what changed on the page.";

    [GeneratedRegex(@"(?i)\.[cm]?[jt]sx?$")]
    private static partial Regex ScriptFile();

    // An import whose names are never read, such as one made only for what the script does, can still pass.
    private static IEnumerable<string> PathsOfImportedNames(string code) =>
        StaticImport().Matches(code)
            .Concat(DynamicImport().Matches(code).Where(import => import.Groups["members"].Success ||
                import.Groups["name"].Success && ReadsMember(code, import.Groups["name"].Value)))
            .Select(import => import.Groups["path"].Value);

    // "board.label", "board?.label", "board['label']", "(board as any).label" or "{ label } = board".
    private static bool ReadsMember(string code, string name) =>
        Regex.IsMatch(code, $@"(?<![\w$.]){Regex.Escape(name)}(?:\s+as\s+[^()]*\))?\s*(?:\?\.|!?\.|\[)|\}}\s*=\s*{Regex.Escape(name)}(?![\w$])");

    // The type of the page's script tag that loads the script (empty when it has none), or null when the page does not load it.
    private static string? ScriptTagType(ClassicScriptProject project, string page, string html, string script)
    {
        foreach (Match tag in CommentOrScriptTag().Matches(html))
        {
            string attributes = tag.Groups["attributes"].Value;
            string source = WithoutQuery(SourceAttribute().Match(attributes).Groups["value"].Value);
            if (source.Length == 0 || source.Contains(':') || source.StartsWith("//", StringComparison.Ordinal)) continue;

            // A path from the site's root is taken from the page's folder, which is the folder a small site serves.
            string path = project.Relative(Path.Combine(Path.GetDirectoryName(page) ?? string.Empty, source.TrimStart('/')));
            if (PathComparison.Comparer.Equals(path, script)) return TypeAttribute().Match(attributes).Groups["value"].Value;
        }

        return null;
    }

    // Whether a test names the script by its path in the project, written in one piece or as the parts of a join call.
    private static bool Names(string test, string script) =>
        Regex.IsMatch(Regex.Replace(test, @"[""']\s*,\s*[""']", "/"), $@"(?:[""'`]|\./|\}}/){Regex.Escape(script)}[""'`]");

    private static string WithoutQuery(string path) => path.Split('?', '#')[0];
}

/// <summary>The files of a plan's project, as the search for classic scripts needs them.</summary>
internal sealed class ClassicScriptProject
{
    private const long MaxFileBytes = 1_000_000;

    private readonly Lazy<IReadOnlyList<string>> _files;

    /// <summary>Describes the project of a plan. Its folder is listed only when the files are first asked for.</summary>
    /// <param name="root">The project folder.</param>
    /// <param name="plannedFiles">The files the plan's steps may change.</param>
    /// <param name="newTests">The test files the step writes, which say nothing about how the project works today.</param>
    internal ClassicScriptProject(string root, IEnumerable<string> plannedFiles, IEnumerable<string> newTests)
    {
        Root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        PlannedFiles = plannedFiles.Select(Relative).ToHashSet(PathComparison.Comparer);
        _files = new(() => [.. FleetPlanContext.SnapshotFiles(Root).Select(Relative)
            .Except(newTests.Select(Relative), PathComparison.Comparer).Order(StringComparer.Ordinal)]);
    }

    /// <summary>The project folder.</summary>
    internal string Root { get; }

    /// <summary>The files the plan's steps may change, as paths inside the project folder.</summary>
    internal IReadOnlySet<string> PlannedFiles { get; }

    /// <summary>The project's files without the step's new tests, as sorted paths inside the project folder.</summary>
    internal IReadOnlyList<string> Files => _files.Value;

    /// <summary>A path inside the project folder, with forward slashes and without "..".</summary>
    internal string Relative(string path) => Path.GetRelativePath(Root, Path.GetFullPath(Path.Combine(Root, path))).Replace('\\', '/');

    /// <summary>The text of a file of the project; null when it is outside the folder, missing, very large or not readable.</summary>
    internal string? Read(string relative)
    {
        try
        {
            var file = new FileInfo(Path.Combine(Root, relative));
            bool inside = !relative.StartsWith("../", StringComparison.Ordinal) && !Path.IsPathRooted(relative);
            return inside && file.Exists && file.Length <= MaxFileBytes ? File.ReadAllText(file.FullName) : null;
        }
        catch (Exception exception) when (FileErrors.IsExpected(exception))
        {
            return null;
        }
    }
}
