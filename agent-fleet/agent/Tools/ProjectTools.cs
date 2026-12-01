using System.Text;

namespace AgentFleet;

/// <summary>
/// More small, precise tools for local models: see a whole project at a glance with how to build and test it,
/// move or delete one file, and call an HTTP API. Same posture as the other hub tools: no path allowlist and no
/// approval step, by the owner's choice.
/// </summary>
internal static partial class ProjectTools
{
    private const int MaxOverviewLines = 350;
    private const int MaxResponseCharacters = 20_000;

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

    /// <summary>A folder tree (dependency and build folders skipped) and what the project files say about building and testing.</summary>
    public static string ProjectOverview(string path, int? depth)
    {
        string root = HubFileSystemTools.Resolve(string.IsNullOrWhiteSpace(path) ? "." : path);
        if (!Directory.Exists(root))
        {
            return File.Exists(root) ? $"Error: {root} is a file. Give the project's folder." : $"Error: folder not found: {root}";
        }

        int maxDepth = Math.Clamp(depth ?? 3, 1, 6);
        var lines = new List<string> { $"{root} (folders {maxDepth} deep; {string.Join(", ", HubFileSystemTools.SkippedFolderNames.Order().Take(8))} and similar are skipped)" };
        bool truncated = false;
        WalkFolders(root, 0, maxDepth, lines, ref truncated);

        List<string> hints = BuildHints(root);
        string? readme = new[] { "README.md", "README", "readme.md", "README.txt" }.Select(name => Path.Combine(root, name)).FirstOrDefault(File.Exists);
        var result = new StringBuilder(string.Join('\n', lines));
        if (truncated)
        {
            result.Append($"\n[tree cut at {MaxOverviewLines} lines: use a smaller depth or look inside one folder]");
        }

        result.Append("\n\nHow to build and test, from the project files:\n");
        result.Append(hints.Count > 0 ? string.Join('\n', hints) : "- nothing recognised (no package.json, .csproj, pyproject.toml, Cargo.toml, go.mod, pom.xml, Makefile...)");
        if (readme is not null)
        {
            result.Append(ReadmeIntro(readme));
        }

        return result.ToString();
    }
}
