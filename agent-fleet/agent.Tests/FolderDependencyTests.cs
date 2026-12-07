using System.Text.RegularExpressions;

namespace AgentFleet.Tests;

// All of the backend shares one namespace, so the compiler does not say which folder may use which. These tests read the source and
// keep the folders in a fixed order, low to high: a folder may name types of its own folder and of the folders below it, never of
// one above it. A type that has to be reached from below is moved down, or a small interface for it is declared below and the upper
// folder implements it (the edit check port in Workspace, implemented by Planning, is the example).
//
// Known limits of the scan: it maps each top-level type to the folder of its file, sees an identifier that names such a type wherever
// it is not written after a dot, and skips comments and string literals (so a type named only inside an interpolated string hole is
// not seen). A type declared in two folders is skipped by the layer rules, and a separate test fails on it. A member that happens to share a type's name can show up as a false edge;
// if that ever happens, rename the member rather than weakening the test.
public sealed class FolderDependencyTests
{
    // The folders, lowest first. Each may depend on those before it.
    private static readonly string[] Layers =
    [
        "Common", "Config", "Diagnostics", "Machines", "Context", "Workspace", "Tools", "Planning", "Chat",
        "Lab", "Setup", "Api", "Hosting", RootFolder,
    ];

    private const string RootFolder = "(root)";

    private const string PlanningRoot = "Planning(root)";

    // Pairs of folders inside Planning that used to depend on each other both ways. Each entry is (lower, higher): the lower folder may
    // not name a type declared in the higher one. The upper folders are built on the lower ones, so a type that both need is declared in
    // the lower one. Runner parts are written as Runner/<part>; the files directly in Runner are Runner(root).
    private static readonly (string Lower, string Higher)[] PlanningOneWay =
    [
        ("Checks", "Prompts"), ("Checks", "Proposing"), ("Checks", "Repair"), ("Proposing", "Prompts"), ("Prompts", "Repair"),
        ("Runner/Acceptance", "Runner/Run"), ("Runner/Acceptance", "Runner/Verification"), ("Runner/Attempts", "Runner/Run"),
        ("Runner/Attempts", "Runner/Steps"), ("Runner/Parallel", "Runner/Run"), ("Runner/Parking", "Runner/Run"),
        ("Runner/Parking", "Runner/Steps"), ("Runner/Recovery", "Runner/Run"), ("Runner/Routing", "Runner/Verification"),
        ("Runner/Rulings", "Runner/Run"), ("Runner/StartingState", "Runner/Run"), ("Runner/Steps", "Runner/Run"),
        ("Runner/Verification", "Runner/Run"), ("Runner/RunLog", "Runner/StartingState"), ("Runner/RunLog", "Runner/Steps"),
        ("Runner/RunLog", "Runner/Verification"), ("Runner/Verification", "Runner/Steps"), ("Runner/Steps", "Runner(root)"),
        ("Checks", "PlanTools"), ("Storage", "PlanTools"), ("Checks", "Runner/Attempts"), ("Repair", "Runner/Attempts"),
        ("Runner/Acceptance", "Runner/Attempts"), ("Runner/StartingState", "Runner/Acceptance"), ("Runner/Core", "Runner/Attempts"),
        ("Runner/Recovery", "Runner/Attempts"), ("Runner/Verification", "Runner/Attempts"),
    ];

    // Types that may be declared (as partial parts) in more than one top-level folder. Keep this empty: a partial type belongs to one folder.
    private static readonly HashSet<string> SplitTypesAllowed = new(StringComparer.Ordinal);

    // Comments and string literals, which name nothing in the code.
    private static readonly Regex CommentOrString = new(
        @"//[^\r\n]*|/\*[\s\S]*?\*/|""""""[\s\S]*?""""""|[$@]*@[$@]*""(?:[^""]|"""")*""|\$?""(?:\\.|[^""\\\r\n])*""|'(?:\\.|[^'\\\r\n])*'");

    // A top-level declaration: it starts at the first column, after its modifiers.
    private static readonly Regex Declaration = new(
        @"^(?:[a-z]+\s+)*(?:class|struct|record|interface|enum)\s+(?<name>[A-Z]\w*)|^(?:[a-z]+\s+)*delegate\s+[^;(]*?\b(?<name>[A-Z]\w*)\s*\(",
        RegexOptions.Multiline);

    // An identifier that is not a member access, and not a member declared as a string with the same name as a type.
    private static readonly Regex Reference = new(@"(?<![.\w])(?<!string )[A-Z]\w*");

    private sealed record Edge(string From, string To, string File, int Line, string Type);

    [Fact]
    public void Folders_depend_only_on_folders_below_them()
    {
        List<string> problems = [];
        foreach (Edge edge in Scan().Edges)
        {
            if (Rank(edge.From) >= Rank(edge.To))
            {
                continue;
            }

            problems.Add($"{edge.From} -> {edge.To}: {edge.File}:{edge.Line} names {edge.Type}, declared in {edge.To}");
        }

        Assert.True(
            problems.Count == 0,
            "A folder may not depend on a folder above it (low to high: " + string.Join(", ", Layers) + "). Move the type down, or declare a small " +
            "interface below and implement it above." + Environment.NewLine + string.Join(Environment.NewLine, problems.Distinct()));
    }

    [Fact]
    public void There_is_no_folder_cycle()
    {
        string[] cycles = [.. Cycles(Scan().Edges).Select(cycle => string.Join(" <-> ", cycle.Order(StringComparer.Ordinal)))];

        Assert.True(cycles.Length == 0, "Folders that depend on each other in a loop: " + string.Join("; ", cycles));
    }

    [Fact]
    public void A_type_is_declared_in_one_top_level_folder_only()
    {
        // A partial type spread over two folders hides a call from the lower folder into the higher one, because the scan maps
        // each type name to one folder. Declare the type in one folder (move the part that reaches upward down, or the other way).
        string[] split = [.. Scan().DeclaredIn.Where(entry => entry.Value.Count > 1 && !SplitTypesAllowed.Contains(entry.Key))
            .Select(entry => entry.Key + " (" + string.Join(", ", entry.Value.Order(StringComparer.Ordinal)) + ")").Order(StringComparer.Ordinal)];

        Assert.True(split.Length == 0, "Types declared in more than one top-level folder: " + string.Join("; ", split));
    }

    [Fact]
    public void Planning_domain_depends_on_no_other_planning_folder()
    {
        string[] problems = [.. ScanPlanning().Edges
            .Where(edge => edge.From == "Planning/Domain")
            .Select(edge => $"{edge.File}:{edge.Line} names {edge.Type}, declared in {edge.To}").Distinct()];

        Assert.True(problems.Length == 0, "Planning/Domain is the leaf of Planning; move the type it needs into Domain." + Environment.NewLine + string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void Planning_storage_does_not_depend_on_the_runner()
    {
        string[] problems = [.. ScanPlanning().Edges
            .Where(edge => edge.From == "Planning/Storage" && edge.To.StartsWith("Planning/Runner", StringComparison.Ordinal))
            .Select(edge => $"{edge.File}:{edge.Line} names {edge.Type}, declared in {edge.To}").Distinct()];

        Assert.True(problems.Length == 0, "Planning/Storage may not name Planning/Runner types; move the type down." + Environment.NewLine + string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void Planning_folders_that_were_one_loop_stay_one_way()
    {
        Scanned scan = ScanPlanning();
        string[] problems = [.. PlanningOneWay.SelectMany(pair => scan.Edges
            .Where(edge => edge.From == "Planning/" + pair.Lower && edge.To == "Planning/" + pair.Higher)
            .Select(edge => $"Planning/{pair.Lower} -> Planning/{pair.Higher}: {edge.File}:{edge.Line} names {edge.Type}, declared in {edge.To}"))
            .Distinct()];

        Assert.True(
            problems.Length == 0,
            "These Planning folders used to depend on each other both ways. The lower folder may not name a type of the higher one: move the type " +
            "it needs down into the lower folder (or into a folder below both), or pass the higher part in from outside." +
            Environment.NewLine + string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void Planning_folders_have_no_cycle()
    {
        // No exception is allowed: every pair of Planning folders is one-way, and so is every longer loop. A type that two folders need
        // is declared in the lower one (or in Domain); the folders above are built on the ones below.
        string[] cycles = [.. Cycles(ScanPlanning().Edges).Select(cycle => string.Join(" <-> ", cycle.Order(StringComparer.Ordinal)))];

        Assert.True(cycles.Length == 0, "Planning folders that depend on each other in a loop: " + string.Join("; ", cycles));
    }

    [Fact]
    public void Every_top_level_folder_has_a_place_in_the_order()
    {
        string[] unknown = [.. Scan().Folders.Where(folder => Array.IndexOf(Layers, folder) < 0).Order(StringComparer.Ordinal)];

        Assert.True(unknown.Length == 0, "Add the new folder to the layer order in FolderDependencyTests: " + string.Join(", ", unknown));
    }

    [Fact]
    public void The_scan_sees_types_and_their_folders_and_skips_comments_and_strings()
    {
        Scanned scan = Scan();

        Assert.Equal("Planning", scan.FolderOf["PlanRecord"]);
        Assert.Equal("Workspace", scan.FolderOf["IWorkerWorkspaceSession"]);
        Assert.Contains(scan.Edges, edge => edge is { From: "Planning", To: "Workspace" });
        Assert.DoesNotContain("PlanRecord", Reference.Matches(Strip("// PlanRecord and \"PlanRecord\" and 'x'")).Select(match => match.Value));
    }

    private sealed record Scanned(
        IReadOnlyList<Edge> Edges,
        IReadOnlyDictionary<string, string> FolderOf,
        IReadOnlyList<string> Folders,
        IReadOnlyDictionary<string, HashSet<string>> DeclaredIn);

    private static int Rank(string folder) => Array.IndexOf(Layers, folder);

    // Scans the whole backend, one folder per top-level folder.
    private static Scanned Scan() => Scan(parts => parts.Length > 1 ? parts[0] : RootFolder);

    // Scans only the files under Planning, one folder per second-level folder (PlanningRoot for the files directly in Planning). The
    // runner is split one level further: Planning/Runner/<part>, and Planning/Runner(root) for the files directly in Runner.
    private static Scanned ScanPlanning() =>
        Scan(parts => parts switch
        {
            ["Planning", "Runner", _, _, ..] => "Planning/Runner/" + parts[2],
            ["Planning", "Runner", _] => "Planning/Runner(root)",
            ["Planning", _, _, ..] => "Planning/" + parts[1],
            ["Planning", _] => PlanningRoot,
            _ => null,
        });

    private static Scanned Scan(Func<string[], string?> folderOfFile)
    {
        string root = AgentRoot();
        var sources = new List<(string Folder, string Relative, string Code)>();
        foreach (string file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            string[] parts = relative.Split('/');
            if (parts.Any(part => part is "obj" or "bin"))
            {
                continue;
            }

            if (folderOfFile(parts) is { } sourceFolder)
            {
                sources.Add((sourceFolder, relative, Strip(File.ReadAllText(file))));
            }
        }

        var declaredIn = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach ((string folder, _, string code) in sources)
        {
            foreach (Match declared in Declaration.Matches(code))
            {
                string name = declared.Groups["name"].Value;
                if (!declaredIn.TryGetValue(name, out HashSet<string>? folders))
                {
                    declaredIn[name] = folders = [];
                }

                folders.Add(folder);
            }
        }

        Dictionary<string, string> folderOf = declaredIn.Where(entry => entry.Value.Count == 1).ToDictionary(entry => entry.Key, entry => entry.Value.Single(), StringComparer.Ordinal);
        var edges = new List<Edge>();
        foreach ((string folder, string relative, string code) in sources)
        {
            foreach (Match reference in Reference.Matches(code))
            {
                if (folderOf.TryGetValue(reference.Value, out string? target) && target != folder)
                {
                    edges.Add(new Edge(folder, target, relative, code.AsSpan(0, reference.Index).Count('\n') + 1, reference.Value));
                }
            }
        }

        return new Scanned(edges, folderOf, [.. sources.Select(source => source.Folder).Distinct(StringComparer.Ordinal)], declaredIn);
    }

    // The groups of folders that all depend on one another, directly or through others (strongly connected components of two or more).
    private static List<List<string>> Cycles(IReadOnlyList<Edge> edges)
    {
        Dictionary<string, HashSet<string>> next = edges
            .GroupBy(edge => edge.From, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Select(edge => edge.To).ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);
        string[] nodes = [.. next.Keys.Concat(next.Values.SelectMany(to => to)).Distinct(StringComparer.Ordinal)];
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        var low = new Dictionary<string, int>(StringComparer.Ordinal);
        var stack = new Stack<string>();
        var onStack = new HashSet<string>(StringComparer.Ordinal);
        var found = new List<List<string>>();

        void Visit(string node)
        {
            index[node] = low[node] = index.Count;
            stack.Push(node);
            onStack.Add(node);
            foreach (string follow in next.GetValueOrDefault(node) ?? [])
            {
                if (!index.ContainsKey(follow))
                {
                    Visit(follow);
                    low[node] = Math.Min(low[node], low[follow]);
                }
                else if (onStack.Contains(follow))
                {
                    low[node] = Math.Min(low[node], index[follow]);
                }
            }

            if (low[node] != index[node])
            {
                return;
            }

            List<string> group = [];
            string member;
            do
            {
                member = stack.Pop();
                onStack.Remove(member);
                group.Add(member);
            }
            while (member != node);

            if (group.Count > 1)
            {
                found.Add(group);
            }
        }

        foreach (string node in nodes.Where(node => !index.ContainsKey(node)))
        {
            Visit(node);
        }

        return found;
    }

    private static string Strip(string text) =>
        CommentOrString.Replace(text, match => Regex.Replace(match.Value, @"[^\r\n]", " "));

    private static string AgentRoot()
    {
        string? sourceRoot = AppContext.BaseDirectory;
        while (sourceRoot is not null && !File.Exists(Path.Combine(sourceRoot, "agent", "AgentFleet.csproj")))
        {
            sourceRoot = Path.GetDirectoryName(sourceRoot);
        }

        Assert.NotNull(sourceRoot);
        return Path.Combine(sourceRoot, "agent");
    }
}
