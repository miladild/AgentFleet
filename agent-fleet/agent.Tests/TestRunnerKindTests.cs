namespace AgentFleet.Tests;

public sealed class TestRunnerKindTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("runnerkind").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private bool Uses(string packageJson, string command)
    {
        File.WriteAllText(Path.Combine(_folder, "package.json"), packageJson);
        return TestRunnerKind.UsesNodeRunner(_folder, command);
    }

    [Theory]
    [InlineData("npm test")]
    [InlineData("npm run test")]
    [InlineData("pnpm test")]
    [InlineData("yarn test")]
    [InlineData("cd app && npm test")]
    public void A_package_test_command_with_a_node_test_script_is_the_node_runner(string command) =>
        Assert.True(Uses("""{"scripts":{"test":"node --import tsx --test test/*.test.ts"}}""", command));

    [Fact]
    public void A_tsx_test_script_counts() =>
        Assert.True(Uses("""{"scripts":{"test":"tsx --test"}}""", "npm test"));

    [Fact]
    public void A_listed_other_runner_still_wins() =>
        Assert.False(Uses("""{"scripts":{"test":"node --test"},"devDependencies":{"vitest":"1"}}""", "npm test"));

    [Fact]
    public void A_script_of_another_runner_is_not_the_node_runner() =>
        Assert.False(Uses("""{"scripts":{"test":"jest"}}""", "npm test"));

    [Fact]
    public void A_plain_script_or_a_missing_package_file_is_not_the_node_runner()
    {
        Assert.False(Uses("""{"scripts":{"test":"echo hi"}}""", "npm test"));
        File.Delete(Path.Combine(_folder, "package.json"));
        Assert.False(TestRunnerKind.UsesNodeRunner(_folder, "npm test"));
    }

    [Fact]
    public void A_test_script_does_not_matter_when_the_command_is_not_a_package_test() =>
        Assert.False(Uses("""{"scripts":{"test":"node --test"}}""", "make check"));
}
