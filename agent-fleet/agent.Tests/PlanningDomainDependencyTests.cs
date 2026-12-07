using System.Text.RegularExpressions;

namespace AgentFleet.Tests;

// Planning/Domain holds the plan's rules only, so a domain file may not name a type that another folder declares: storage,
// files, network and configuration belong to the folders that do them. These tests read the source and fail when a domain
// file names such a type, names a namespace outside System, or names a package's namespace.
public sealed class PlanningDomainDependencyTests
{
    // The types another folder declares that the domain may still name, each with the reason it is kept.
    private static readonly Dictionary<string, string> AllowedOutsideTypes = new(StringComparer.Ordinal)
    {
        // The failure rules read the two test-output patterns that the dispute reader owns. A copy here would let the two readers
        // drift apart, and the dispute reader is in Planning/Repair, which this change does not touch.
        ["TestDispute"] = "its header and file-name patterns are shared with the dispute reader in Planning/Repair",

        // The worker workspace refuses edits to frozen test files, so it needs their shape and sits below planning; the plan only stores the set.
        ["PlanFrozenTestSet"] = "the frozen test set is declared in Workspace, which the worker workspace and the file checks share",

        // Not a type reference: the attempt number of a run-log event is a stored property, and the name is part of the saved log.
        ["Attempt"] = "the run-log event's attempt number is a stored property of that name, not a reference to the type",
    };

    // The namespaces of the packages the agent uses. A domain file names none of them, not even fully qualified.
    private static readonly Regex PackageNamespace = new(@"\b(?:OllamaSharp|Renci|ClientModel|Microsoft)\b");

    // A using directive that names a namespace other than System or one of its children.
    private static readonly Regex NonSystemUsing = new(@"^\s*(?:global\s+)?using\s+(?:static\s+)?(?!System\b)\w", RegexOptions.Multiline);

    // A type declaration: its keyword starts the line (after its modifiers), so "record is null" in a statement is not one.
    private static readonly Regex DeclaredType = new(
        @"(?m)^\s*(?:(?:public|internal|private|protected|static|sealed|abstract|partial|readonly|file)\s+)*(?:class|record|enum|interface|struct)\s+(?:(?:class|struct)\s+)?(?<name>[A-Za-z_]\w*)");

    // The body of an enum: its members are declared by the domain, so a member that shares a name with a type is not a reference.
    private static readonly Regex EnumBody = new(@"\benum\s+\w+\s*\{(?<body>[^}]*)\}");

    // An identifier that is not a member access (after a dot) and not a member being declared or set (before a single equals sign).
    private static readonly Regex NameReference = new(@"(?<![\w.])(?<name>[A-Za-z_]\w*)\b(?!\s*=(?![=>]))");

    private static readonly Regex Identifier = new(@"[A-Za-z_]\w*");

    // Comments and string literals, which name nothing in the code.
    private static readonly Regex CommentOrString = new(
        @"//[^\r\n]*|/\*[\s\S]*?\*/|""""""[\s\S]*?""""""|[$@]*@[$@]*""(?:[^""]|"""")*""|\$?""(?:\\.|[^""\\\r\n])*""|'(?:\\.|[^'\\\r\n])*'");

    [Fact]
    public void Planning_domain_names_no_type_declared_outside_it()
    {
        (string agentRoot, string domainRoot) = Roots();
        HashSet<string> declaredOutside = DeclaredOutside(agentRoot, domainRoot);
        List<string> offenders = [];
        foreach (string file in DomainFiles(domainRoot))
        {
            string code = Code(File.ReadAllText(file));
            HashSet<string> members = EnumMembers(code);
            foreach (Match reference in NameReference.Matches(code))
            {
                string name = reference.Groups["name"].Value;
                if (declaredOutside.Contains(name) && !members.Contains(name) && !AllowedOutsideTypes.ContainsKey(name))
                {
                    offenders.Add($"{Path.GetRelativePath(agentRoot, file)} names {name}");
                }
            }
        }

        Assert.Empty(offenders.Distinct());
    }

    [Fact]
    public void Planning_domain_uses_only_system_namespaces()
    {
        (_, string domainRoot) = Roots();
        List<string> offenders = [];
        foreach (string file in DomainFiles(domainRoot))
        {
            string text = File.ReadAllText(file);
            if (NonSystemUsing.IsMatch(text) || PackageNamespace.IsMatch(Code(text)))
            {
                offenders.Add(Path.GetFileName(file));
            }
        }

        Assert.Empty(offenders);
    }

    [Fact]
    public void Each_allowed_outside_type_is_still_named_by_the_domain()
    {
        (string agentRoot, string domainRoot) = Roots();
        HashSet<string> declaredOutside = DeclaredOutside(agentRoot, domainRoot);
        HashSet<string> named = DomainFiles(domainRoot)
            .SelectMany(file => NameReference.Matches(Code(File.ReadAllText(file))).Select(match => match.Groups["name"].Value))
            .ToHashSet(StringComparer.Ordinal);

        foreach (string allowed in AllowedOutsideTypes.Keys)
        {
            Assert.Contains(allowed, declaredOutside);
            Assert.Contains(allowed, named);
        }
    }

    [Fact]
    public void The_scanner_sees_types_declared_in_other_folders_and_skips_comments_and_strings()
    {
        (string agentRoot, string domainRoot) = Roots();

        Assert.Contains("FleetPlanStore", DeclaredOutside(agentRoot, domainRoot));
        Assert.DoesNotContain("FleetPlanStore", NameReference.Matches(Code("// FleetPlanStore, and \"FleetPlanStore\"")).Select(match => match.Value));
    }

    private static (string AgentRoot, string DomainRoot) Roots()
    {
        string? sourceRoot = AppContext.BaseDirectory;
        while (sourceRoot is not null && !File.Exists(Path.Combine(sourceRoot, "agent", "AgentFleet.csproj")))
        {
            sourceRoot = Path.GetDirectoryName(sourceRoot);
        }

        Assert.NotNull(sourceRoot);
        string agentRoot = Path.Combine(sourceRoot, "agent");
        return (agentRoot, Path.Combine(agentRoot, "Planning", "Domain") + Path.DirectorySeparatorChar);
    }

    private static IEnumerable<string> DomainFiles(string domainRoot) =>
        Directory.EnumerateFiles(domainRoot, "*.cs", SearchOption.AllDirectories);

    // The type names declared by the agent's source outside Planning/Domain (the build output is skipped).
    private static HashSet<string> DeclaredOutside(string agentRoot, string domainRoot)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (string file in Directory.EnumerateFiles(agentRoot, "*.cs", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(agentRoot, file);
            if (file.StartsWith(domainRoot, StringComparison.OrdinalIgnoreCase) ||
                relative.Split(Path.DirectorySeparatorChar).Any(part => part is "obj" or "bin"))
            {
                continue;
            }

            foreach (Match declared in DeclaredType.Matches(Code(File.ReadAllText(file))))
            {
                names.Add(declared.Groups["name"].Value);
            }
        }

        return names;
    }

    private static HashSet<string> EnumMembers(string code) =>
        EnumBody.Matches(code)
            .SelectMany(match => Identifier.Matches(match.Groups["body"].Value).Select(identifier => identifier.Value))
            .ToHashSet(StringComparer.Ordinal);

    private static string Code(string text) => CommentOrString.Replace(text, " ");
}
