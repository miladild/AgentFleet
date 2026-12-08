using System.Diagnostics;

namespace AgentFleet.Tests;

// The glob rules of find_files and the fileGlob of search_files, which are the same on the hub and on a worker. The hub and the
// worker used to read "?" and "**/" differently: the worker let "?" match a slash and made "**/" need at least one folder.
public sealed class FileGlobTests
{
    [Theory]
    [InlineData("?.cs", "a.cs", true)]
    [InlineData("?.cs", "ab.cs", false)]
    [InlineData("?.cs", ".cs", false)]
    [InlineData("src?app.ts", "src/app.ts", false)]
    [InlineData("src?app.ts", "src_app.ts", true)]
    [InlineData("a/?/b.ts", "a/x/b.ts", true)]
    [InlineData("a/?/b.ts", "a/b.ts", false)]
    public void A_question_mark_matches_exactly_one_character_that_is_not_a_slash(string glob, string path, bool expected) =>
        Assert.Equal(expected, FileGlob.ToRegex(glob).IsMatch(path));

    [Theory]
    [InlineData("src/**/x.ts", "src/x.ts", true)]
    [InlineData("src/**/x.ts", "src/a/x.ts", true)]
    [InlineData("src/**/x.ts", "src/a/b/c/x.ts", true)]
    [InlineData("src/**/x.ts", "lib/src/x.ts", false)]
    [InlineData("src/**/x.ts", "srcx.ts", false)]
    [InlineData("**/*.cs", "a.cs", true)]
    [InlineData("**/*.cs", "deep/er/a.cs", true)]
    [InlineData("**/*.cs", "a.csx", false)]
    [InlineData("src/**", "src/a/b.ts", true)]
    public void A_double_star_with_a_slash_matches_zero_or_more_whole_folders(string glob, string path, bool expected) =>
        Assert.Equal(expected, FileGlob.ToRegex(glob).IsMatch(path));

    [Theory]
    [InlineData("*.cs", "App.cs", true)]
    [InlineData("*.cs", "src/App.cs", false)]
    [InlineData("src/*.ts", "src/a.ts", true)]
    [InlineData("src/*.ts", "src/deep/a.ts", false)]
    [InlineData("*.CS", "app.cs", true)]
    [InlineData(@"src\*.ts", "src/a.ts", true)]
    [InlineData("a.b", "axb", false)]
    [InlineData("(x)+[y].txt", "(x)+[y].txt", true)]
    [InlineData("file", "file.txt", false)]
    public void A_star_stays_in_one_segment_and_every_other_character_stands_for_itself(string glob, string path, bool expected) =>
        Assert.Equal(expected, FileGlob.ToRegex(glob).IsMatch(path));

    [Fact]
    public void A_pattern_with_many_stars_does_not_stall_on_a_long_name()
    {
        var watch = Stopwatch.StartNew();

        bool matched = FileGlob.ToRegex("*a*a*a*a*a*a*a*a*a*a*a*b").IsMatch(new string('a', 5_000));

        Assert.False(matched);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"took {watch.Elapsed}");
    }

    [Theory]
    [InlineData("*.cs", false)]
    [InlineData("src/*.cs", true)]
    [InlineData(@"src\*.cs", true)]
    public void A_pattern_with_a_slash_is_matched_against_the_path(string glob, bool expected) =>
        Assert.Equal(expected, FileGlob.MatchesWholePath(glob));
}
