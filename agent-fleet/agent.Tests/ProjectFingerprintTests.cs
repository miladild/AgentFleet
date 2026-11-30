namespace AgentFleet.Tests;

// The project fingerprint is the stop-mark check: the same tree gives the same value, and any change a step could be charged with changes it.
public sealed class ProjectFingerprintTests : IDisposable
{
    private static readonly DateTime Stamp = new(2026, 11, 30, 3, 0, 0, DateTimeKind.Utc);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "fleet-fingerprint-" + Guid.NewGuid().ToString("N"));

    public ProjectFingerprintTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "src"));
        WriteFile("src/a.ts", "one", Stamp);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private void WriteFile(string relative, string text, DateTime lastWriteUtc)
    {
        string path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        File.SetLastWriteTimeUtc(path, lastWriteUtc);
    }

    private string? Fingerprint() => ProjectFingerprint.Of(_root);

    [Fact]
    public void The_same_tree_gives_the_same_value()
    {
        string? first = Fingerprint();

        Assert.NotNull(first);
        Assert.Matches("^[0-9A-F]{64}$", first);
        Assert.Equal(first, Fingerprint());
    }

    [Fact]
    public void Adding_a_file_changes_the_value()
    {
        string? before = Fingerprint();

        WriteFile("src/b.ts", "two", Stamp);

        Assert.NotEqual(before, Fingerprint());
    }

    [Fact]
    public void Removing_a_file_changes_the_value()
    {
        WriteFile("src/b.ts", "two", Stamp);
        string? before = Fingerprint();

        File.Delete(Path.Combine(_root, "src", "b.ts"));

        Assert.NotEqual(before, Fingerprint());
    }

    [Fact]
    public void Rewriting_a_file_with_the_same_length_changes_the_value_through_its_time()
    {
        string? before = Fingerprint();

        WriteFile("src/a.ts", "two", Stamp.AddMinutes(5));

        Assert.NotEqual(before, Fingerprint());
    }

    [Fact]
    public void Changing_the_length_of_a_file_changes_the_value()
    {
        string? before = Fingerprint();

        WriteFile("src/a.ts", "one and more", Stamp);

        Assert.NotEqual(before, Fingerprint());
    }

    [Theory]
    [InlineData("node_modules/left-pad/index.js")]
    [InlineData(".git/HEAD")]
    [InlineData(".agent-fleet/state.json")]
    [InlineData("bin/app.dll")]
    public void Files_in_dependency_build_and_fleet_folders_do_not_change_the_value(string relative)
    {
        string? before = Fingerprint();

        WriteFile(relative, "changed", Stamp.AddDays(1));

        Assert.Equal(before, Fingerprint());
    }

    [Fact]
    public void A_missing_project_folder_has_no_fingerprint()
    {
        Assert.Null(ProjectFingerprint.Of(Path.Combine(_root, "missing")));
        Assert.Null(ProjectFingerprint.Of(null));
        Assert.Null(ProjectFingerprint.Of(""));
    }
}
