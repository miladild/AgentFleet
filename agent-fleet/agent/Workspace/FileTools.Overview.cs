using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// The project overview of the file tools: a folder tree limited by depth and line count, what the project files say about
/// building and testing, and the opening of the readme.
/// </summary>
internal sealed partial class FileTools
{
    /// <summary>The most tree lines an overview shows before it says the tree was cut.</summary>
    internal const int MaxOverviewLines = 350;

    // A project file larger than this is not read for hints.
    private const long MaxHintFileBytes = 1024 * 1024;

    // What tells the model how a project is built and tested, in the order worth reading.
    private static readonly (string Pattern, string How)[] ProjectFiles =
    [
        ("*.sln", "dotnet build / dotnet test on the solution"),
        ("*.slnx", "dotnet build / dotnet test on the solution"),
        ("*.csproj", "dotnet build, dotnet test (test projects), dotnet run (apps)"),
        ("pyproject.toml", "Python project: pip install -e . , then pytest if there are tests"),
        ("requirements.txt", "Python: pip install -r requirements.txt"),
        ("Cargo.toml", "cargo build, cargo test"),
        ("go.mod", "go build ./..., go test ./..."),
        ("pom.xml", "mvn package, mvn test"),
        ("build.gradle", "gradle build, gradle test"),
        ("build.gradle.kts", "gradle build, gradle test"),
        ("CMakeLists.txt", "cmake -B build, cmake --build build"),
        ("Dockerfile", "docker build ."),
        ("docker-compose.yml", "docker compose up"),
        ("compose.yaml", "docker compose up"),
    ];

    private static readonly string[] ReadmeNames = ["README.md", "README", "README.txt"];

    /// <summary>
    /// A folder tree (dependency and build folders, secret files and the insides of links left out) and what the project files say
    /// about building and testing. Folders come before files at each level, each in name order; a folder at the depth limit shows
    /// how many entries it holds.
    /// </summary>
    public string ProjectOverview(string? path, int? depth)
    {
        string root = storage.Resolve(path);
        string shown = storage.Show(path, root);
        storage.Audit("project_overview");
        int maxDepth = Math.Clamp(depth ?? 3, 1, 6);
        using IDisposable held = storage.Enter();
        if (!storage.DirectoryExists(root))
        {
            return storage.FileExists(root)
                ? $"Error: {shown}{storage.Place} is a file. Give the project's folder."
                : $"Error: folder not found{storage.Place}: {shown}";
        }

        var lines = new List<string>
        {
            $"{shown}{storage.Place} (folders {maxDepth} deep; {string.Join(", ", WorkerPathRules.SkippedDirectories.Order().Take(8))} and similar are skipped)",
        };
        bool truncated = false;
        AddTree(root, root, 0, maxDepth, lines, ref truncated);

        IReadOnlyList<FileToolEntry> rootFiles = [.. (storage.List(root) ?? []).Where(entry => IsReadableFile(root, entry))];
        List<string> hints = BuildHints(rootFiles);
        var result = new StringBuilder(string.Join('\n', lines));
        if (truncated)
        {
            result.Append($"\n[tree cut at {MaxOverviewLines} lines: use a smaller depth or look inside one folder]");
        }

        result.Append("\n\nHow to build and test, from the project files:\n");
        result.Append(hints.Count > 0 ? string.Join('\n', hints) : "- nothing recognised (no package.json, .csproj, pyproject.toml, Cargo.toml, go.mod, pom.xml, Makefile...)");
        if (ReadmeNames.Select(name => Named(rootFiles, name)).FirstOrDefault(entry => entry is not null) is { } readme)
        {
            result.Append(ReadmeIntro(readme));
        }

        return result.ToString();
    }

    // Folders before files, each level in name order; dependency and build folders and hidden names skipped, links shown but never
    // followed. Stops at the line cap.
    private void AddTree(string root, string directory, int level, int maxDepth, List<string> lines, ref bool truncated)
    {
        if (truncated || storage.List(directory) is not { } entries)
        {
            return;
        }

        string indent = new(' ', level * 2);
        IEnumerable<FileToolEntry> shown = entries.Where(entry => storage.IsVisible(root, entry.FullPath))
            .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase);
        foreach (FileToolEntry folder in shown.Where(entry => entry is { IsDirectory: true, IsLink: false } && !WorkerPathRules.SkippedDirectories.Contains(entry.Name)))
        {
            bool atLimit = level + 1 >= maxDepth;
            if (!AddTreeLine(lines, ref truncated, $"{indent}{folder.Name}/" + (atLimit ? $" ({CountEntries(folder.FullPath)})" : string.Empty)))
            {
                return;
            }

            if (!atLimit)
            {
                AddTree(root, folder.FullPath, level + 1, maxDepth, lines, ref truncated);
            }
        }

        foreach (FileToolEntry file in shown.Where(entry => !entry.IsDirectory || entry.IsLink))
        {
            if (!AddTreeLine(lines, ref truncated, $"{indent}{file.Name}" + (file.IsLink ? " (link)" : string.Empty)))
            {
                return;
            }
        }
    }

    private static bool AddTreeLine(List<string> lines, ref bool truncated, string line)
    {
        if (lines.Count >= MaxOverviewLines)
        {
            truncated = true;
            return false;
        }

        lines.Add(line);
        return true;
    }

    private string CountEntries(string folder)
    {
        if (storage.List(folder) is not { } entries)
        {
            return "not readable";
        }

        int folders = entries.Count(entry => entry.IsDirectory);
        return $"{entries.Count - folders} files, {folders} folders";
    }

    // What the project files in the folder say about building and testing, in the order worth reading.
    private List<string> BuildHints(IReadOnlyList<FileToolEntry> rootFiles)
    {
        var hints = new List<string>();
        foreach ((string pattern, string how) in ProjectFiles)
        {
            Regex matcher = FileGlob.ToRegex(pattern);
            string[] found = [.. rootFiles.Select(file => file.Name).Where(name => matcher.IsMatch(name)).Order(StringComparer.OrdinalIgnoreCase)];
            if (found.Length > 0)
            {
                hints.Add($"- {string.Join(", ", found.Take(3))}: {how}");
            }
        }

        if (Named(rootFiles, "package.json") is { } packageJson)
        {
            hints.Insert(0, $"- package.json: {DescribePackageJson(packageJson, rootFiles)}");
        }

        if (Named(rootFiles, "Makefile") is { } makefile)
        {
            hints.Add(MakefileHint(makefile));
        }

        return hints;
    }

    private string MakefileHint(FileToolEntry makefile)
    {
        string[] targets = [.. ReadHintLines(makefile)
            .Select(line => MakeTargetPattern().Match(line))
            .Where(match => match.Success && !match.Groups[1].Value.StartsWith('.'))
            .Select(match => match.Groups[1].Value).Distinct().Take(12)];
        return $"- Makefile: make {(targets.Length > 0 ? string.Join(", make ", targets) : "(no targets found)")}";
    }

    // The first few non-blank lines of the readme, cut to 500 characters, as a paragraph that follows the hints.
    private string ReadmeIntro(FileToolEntry readme)
    {
        string intro = string.Join(' ', ReadHintLines(readme).Where(line => !string.IsNullOrWhiteSpace(line)).Take(6)).Trim();
        return $"\n\n{readme.Name} begins: {(intro.Length > 500 ? intro[..500] + "..." : intro)}";
    }

    private string DescribePackageJson(FileToolEntry packageJson, IReadOnlyList<FileToolEntry> rootFiles)
    {
        if (ReadHintText(packageJson) is not { } text)
        {
            return "present but not readable as JSON";
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(text, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            string manager = Named(rootFiles, "pnpm-lock.yaml") is not null ? "pnpm" : Named(rootFiles, "yarn.lock") is not null ? "yarn" : "npm";
            if (document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("scripts", out JsonElement scripts) && scripts.ValueKind == JsonValueKind.Object)
            {
                string[] names = [.. scripts.EnumerateObject().Select(script => script.Name).Take(15)];
                return names.Length > 0
                    ? $"{manager} install, then {manager} run <script>; scripts: {string.Join(", ", names)}"
                    : $"{manager} install (no scripts)";
            }

            return $"{manager} install (no scripts)";
        }
        catch (JsonException)
        {
            return "present but not readable as JSON";
        }
    }

    // A plain file in the overviewed folder that may be read for hints: not a folder, not a link, not a secret.
    private bool IsReadableFile(string root, FileToolEntry entry) =>
        entry is { IsDirectory: false, IsLink: false } && storage.IsVisible(root, entry.FullPath);

    private static FileToolEntry? Named(IReadOnlyList<FileToolEntry> files, string name) =>
        files.FirstOrDefault(file => string.Equals(file.Name, name, StringComparison.OrdinalIgnoreCase));

    // The first 200 lines of a project file, or none when it is too large or cannot be read.
    private string[] ReadHintLines(FileToolEntry file) =>
        ReadHintText(file) is { } text ? [.. text.Split('\n').Take(200).Select(line => line.TrimEnd('\r'))] : [];

    private string? ReadHintText(FileToolEntry file)
    {
        if (storage.ReadSmallFile(file.FullPath, MaxHintFileBytes) is not { } bytes)
        {
            return null;
        }

        using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    [GeneratedRegex(@"^([A-Za-z0-9_.-]+)\s*:(?!=)")]
    private static partial Regex MakeTargetPattern();
}
