using System.Text.RegularExpressions;

namespace AgentFleet.Tests;

// All of the backend shares one namespace, so the compiler does not say which folder may use which. These tests read the source and
// keep the folders in a fixed order, low to high: a folder may name types of its own folder and of the folders below it, never of
// one above it. A type that has to be reached from below is moved down, or a small interface for it is declared below and the upper
// folder implements it (the edit check port in Workspace, implemented by Planning, is the example).
//
// Known limits of the scan: it maps each top-level type to the folder of its file, sees an identifier that names such a type wherever
// it is not written after a dot, and skips comments and string literals (so a type named only inside an interpolated string hole is
// not seen). A type declared in two folders is skipped. A member that happens to share a type's name can show up as a false edge;
// if that ever happens, rename the member rather than weakening the test.
public sealed class FolderDependencyTests
{
    // The folders, lowest first. Each may depend on those before it.
    private static readonly string[] Layers =
    [
        "Common", "Config", "Diagnostics", "Machines", "Context", "Workspace", "Tools", "Planning", "Chat",
        "Lab", "Setup", "Api", "Hosting", RootFolder,
    ];

    // The one cycle that is still allowed: Workspace names two plan types, because staging and resuming a worker's copy of the
    // project take the plan and the step as they are. It goes away when those methods take a small record of what they read.
    private static readonly string[] AllowedCycle = ["Planning", "Tools", "Workspace"];

    // The upward edges that are still allowed, by the types they name, each with the reason it is kept.
    private static readonly Dictionary<(string From, string To), Dictionary<string, string>> AllowedUpward = new()
    {
        [("Workspace", "Planning")] = new(StringComparer.Ordinal)
        {
            ["PlanRecord"] = "worker staging and recovery take the plan",
            ["PlanStep"] = "worker staging and recovery take the step",
            ["FleetPlanContext"] = "recovery asks which paths the step declares",
        },
    };

    private const string RootFolder = "(root)";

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
    public void Folders_depend_only_on_folders_below_them_except_for_the_listed_edges()
    {
        List<string> problems = [];
        foreach (Edge edge in Scan().Edges)
        {
            if (Rank(edge.From) >= Rank(edge.To))
            {
                continue;
            }

            if (AllowedUpward.TryGetValue((edge.From, edge.To), out Dictionary<string, string>? types) && types.ContainsKey(edge.Type))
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
    public void The_only_folder_cycle_is_the_allowed_one()
    {
        Scanned scan = Scan();
        List<string> offenders = [];
        foreach (List<string> cycle in Cycles(scan.Edges))
        {
            if (!cycle.All(AllowedCycle.Contains))
            {
                offenders.Add(string.Join(" <-> ", cycle.Order(StringComparer.Ordinal)));
            }
        }

        Assert.True(
            offenders.Count == 0,
            "Folders that depend on each other in a loop, beyond the allowed " + string.Join(", ", AllowedCycle) + ": " + string.Join("; ", offenders));
    }

    [Fact]
    public void Each_listed_upward_edge_is_still_used()
    {
        Scanned scan = Scan();
        foreach (((string from, string to), Dictionary<string, string> types) in AllowedUpward)
        {
            foreach (string type in types.Keys)
            {
                Assert.True(
                    scan.Edges.Any(edge => edge.From == from && edge.To == to && edge.Type == type),
                    $"{from} no longer names {type} from {to}: remove it from the list of allowed edges" +
                    (AllowedUpward.Count == 1 && types.Count == 1 ? " and shrink the allowed cycle." : "."));
            }
        }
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

    private sealed record Scanned(IReadOnlyList<Edge> Edges, IReadOnlyDictionary<string, string> FolderOf, IReadOnlyList<string> Folders);

    private static int Rank(string folder) => Array.IndexOf(Layers, folder);

    private static Scanned Scan()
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

            sources.Add((parts.Length > 1 ? parts[0] : RootFolder, relative, Strip(File.ReadAllText(file))));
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

        return new Scanned(edges, folderOf, [.. sources.Select(source => source.Folder).Distinct(StringComparer.Ordinal)]);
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
