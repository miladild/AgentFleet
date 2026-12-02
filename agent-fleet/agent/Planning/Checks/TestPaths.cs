using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>Recognizes test files, for the tools that treat test code differently from project code.</summary>
internal static partial class TestPaths
{
    /// <summary>
    /// True for a test file, by where it lives or how it is named (tests/, __tests__, foo.test.ts, foo_spec.rb, FooTests.cs,
    /// test_foo.py).
    /// </summary>
    internal static bool IsTestPath(string path) => TestPath().IsMatch(path.Replace('\\', '/'));

    [GeneratedRegex(@"(^|/)(tests?|__tests__|specs?)(/|$)|[._-](test|spec)s?\.[^/.]+$|(?-i:[a-z0-9](Test|Tests|Spec)\.[^/.]+$)|(^|/)test[_-][^/]*$", RegexOptions.IgnoreCase)]
    private static partial Regex TestPath();
}
