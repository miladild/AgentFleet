using System.Text.RegularExpressions;

namespace AgentFleet.Tests;

// Every FLEET_ environment setting the backend reads must be named in the configuration reference, so a new setting cannot ship
// undocumented. The names come from the quoted literals in the backend's sources, and each one must appear in the reference in
// code font.
public sealed class SettingsDocumentationTests
{
    private const string RootMarker = "AgentFleet.slnx";
    private static readonly string[] ReferencePaths = ["docs/configuration.md", "docs/environment-variables.md", "docs/http-api.md"];
    private const string BackendPath = "agent-fleet/agent";

    // A quoted name that is a prefix of a family of settings, not a setting of its own. Each entry says why it is allowed.
    private static readonly Dictionary<string, string> PrefixAllowList = new(StringComparer.Ordinal)
    {
        ["FLEET_HARNESS_"] = "The repair-loop switches are read as this prefix followed by a name (for example FLEET_HARNESS_ENABLE_FILE_GUARD). " +
            "Each switch is named in full in the reference, so only the prefix itself is exempt.",
    };

    // A floor, so that a wrong root or an empty folder fails the test instead of passing with nothing to check.
    private const int MinimumSettings = 20;
    private const int MinimumSourceFiles = 100;

    private static readonly Regex QuotedSetting = new("\"(FLEET_[A-Z0-9_]+)\"", RegexOptions.CultureInvariant);

    [Fact]
    public void Every_FLEET_setting_the_backend_reads_is_named_in_the_configuration_reference()
    {
        string root = FindRepositoryRoot();
        (Dictionary<string, SortedSet<string>> settings, int sourceFiles) = ReadBackendSettings(root);
        string reference = string.Join(Environment.NewLine, ReferencePaths.Select(path => File.ReadAllText(Path.Combine(root, path))));

        Assert.True(settings.Count >= MinimumSettings, $"Found only {settings.Count} setting names in the backend; expected at least {MinimumSettings}.");
        Assert.True(sourceFiles >= MinimumSourceFiles, $"Found only {sourceFiles} source files in the backend; expected at least {MinimumSourceFiles}.");

        List<string> undocumented = settings
            .Where(setting => !PrefixAllowList.ContainsKey(setting.Key) && !reference.Contains(Code(setting.Key), StringComparison.Ordinal))
            .Select(setting => $"{setting.Key} (read in {string.Join(", ", setting.Value)})")
            .ToList();

        Assert.Empty(undocumented);
    }

    [Fact]
    public void Every_prefix_on_the_allow_list_is_still_read_by_the_backend_and_has_a_reason()
    {
        string root = FindRepositoryRoot();
        (Dictionary<string, SortedSet<string>> settings, _) = ReadBackendSettings(root);

        foreach ((string prefix, string reason) in PrefixAllowList)
        {
            Assert.Contains(prefix, settings.Keys);
            Assert.False(string.IsNullOrWhiteSpace(reason), $"The allow-list entry {prefix} has no reason.");
        }
    }

    private static string Code(string name) => "`" + name + "`";

    private static string FindRepositoryRoot()
    {
        for (DirectoryInfo? directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, RootMarker)))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException($"No folder above the test output holds {RootMarker}.");
    }

    private static (Dictionary<string, SortedSet<string>> Settings, int SourceFiles) ReadBackendSettings(string root)
    {
        var settings = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        int sourceFiles = 0;

        foreach (string file in Directory.EnumerateFiles(Path.Combine(root, BackendPath), "*.cs", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (relative.Split('/').Any(part => part is "obj" or "bin"))
            {
                continue;
            }

            sourceFiles++;
            foreach (Match match in QuotedSetting.Matches(File.ReadAllText(file)))
            {
                string name = match.Groups[1].Value;
                if (!settings.TryGetValue(name, out SortedSet<string>? where))
                {
                    where = new SortedSet<string>(StringComparer.Ordinal);
                    settings[name] = where;
                }

                where.Add(relative);
            }
        }

        return (settings, sourceFiles);
    }
}
