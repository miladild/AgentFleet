namespace AgentFleet.Tests;

public sealed partial class FailureLocationTests : IDisposable
{
    private const char Backslash = (char)92;

    private readonly string _root = ScratchPaths.Unique("fleet-location-");

    public FailureLocationTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "src"));
        Directory.CreateDirectory(Path.Combine(_root, "test"));
        Directory.CreateDirectory(Path.Combine(_root, "node_modules", "dep"));
        File.WriteAllLines(Path.Combine(_root, "src", "semver.js"),
            ["'use strict';", "function validate(v) {", "  const prerelease = v.split('-')[1];", "  const ids = prerelease.split('.');", "}"]);
        File.WriteAllLines(Path.Combine(_root, "test", "lru.test.js"),
            ["const test = require('node:test');", "", "test('a', () => {", "  assert.throws(() => new LruCache({ maxSize: 1 }), RangeError);", "});"]);
        File.WriteAllLines(Path.Combine(_root, "node_modules", "dep", "index.js"), ["module.exports = 1;"]);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private const string Heading = "Where it failed (each failing test as written, or the source line a stack frame names):";

    private static int LineOf(string[] lines, string fragment) =>
        Array.FindIndex(lines, line => line.Contains(fragment, StringComparison.Ordinal)) + 1;

    private static int Occurrences(string text, string fragment) => text.Split(fragment).Length - 1;

    private void WriteProjectFile(string relative, string[] lines)
    {
        string path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllLines(path, lines);
    }
}
