namespace AgentFleet.Tests;

public sealed partial class FailureLocationTests
{
    [Fact]
    public void The_block_text_stops_at_3000_characters_and_says_how_many_locations_were_left_out()
    {
        string[] file = Enumerable.Range(1, 6).SelectMany(number => new[]
        {
            $"test('long case {number}', () => {{",
            $"  // {new string('w', 185)}",
            $"  // {new string('w', 185)}",
            $"  // {new string('w', 185)}",
            $"  // {new string('w', 185)}",
            $"  // {new string('w', 185)}",
            $"  // {new string('w', 185)}",
            $"  assert.equal(longCase({number}), true);",
            "});",
        }).ToArray();
        WriteProjectFile(Path.Combine("test", "long.test.js"), file);
        string output = string.Concat(Enumerable.Range(1, 6).Select(number =>
            $"      at TestContext.<anonymous> (test\\long.test.js:{LineOf(file, $"assert.equal(longCase({number}),")}:3)\n"));

        string? where = FailureLocation.Describe(output, _root);

        Assert.NotNull(where);
        Assert.True(where.Length <= 3000, $"text is {where.Length} characters");
        int shown = Occurrences(where, "(the failing test as written)");
        Assert.Equal(2, shown);
        Assert.Contains("(4 more failing locations not shown)", where);
    }

    [Fact]
    public void Each_failing_test_of_a_long_node_run_is_shown_with_its_input_after_the_check_summary_shortens_it()
    {
        string[] file = Enumerable.Range(1, 5).SelectMany(number => new[]
        {
            $"test('case {number}', () => {{",
            $"  // Rule {number}: the made-up value must match the table.",
            $"  const input{number} = Date.UTC(2026, 5, {number});",
            $"  assert.equal(lookup(input{number}), 'open');",
            "});",
        }).ToArray();
        WriteProjectFile(Path.Combine("test", "hours.test.ts"), file);
        string Failure(int number) =>
            $"✖ case {number} (0.4ms)\n  AssertionError [ERR_ASSERTION]: Expected values to be strictly equal:\n\n  'closed' !== 'open'\n\n" +
            $"      at TestContext.<anonymous> (test\\hours.test.ts:{LineOf(file, $"assert.equal(lookup(input{number}),")}:10)\n" +
            "      at Test.runInAsyncScope (node:async_hooks:227:14)\n" +
            string.Concat(Enumerable.Range(0, 12).Select(frame => $"      at Test.run (node:internal/test_runner/test:{frame}:25)\n"));
        string output = "Exit code: 1\n--- stdout ---\n" + string.Concat(Enumerable.Range(1, 5).Select(Failure)) +
                        "ℹ tests 5\nℹ pass 0\nℹ fail 5\n\n✖ failing tests:\n\n" + string.Concat(Enumerable.Range(1, 5).Select(Failure));
        Assert.True(output.Length > 2500);

        string shown = PlanTools.ShortenCheckOutput(output);
        string? where = FailureLocation.Describe(shown, _root)?.Replace("\r\n", "\n");

        Assert.NotNull(where);
        Assert.Equal(5, Occurrences(where, "(the failing test as written)"));
        for (int number = 1; number <= 5; number++)
        {
            Assert.Contains($"const input{number} = Date.UTC(2026, 5, {number});", where);
        }
    }

    [Fact]
    public void A_test_block_longer_than_the_text_limit_is_shown_as_its_single_failing_line()
    {
        string[] file = [.. new[] { "test('huge', () => {" }, .. Enumerable.Range(0, 14).Select(line => $"  // {new string('h', 183)}"),
                         "  assert.equal(huge(), true);"];
        WriteProjectFile(Path.Combine("test", "huge.test.js"), file);
        string output = $"AssertionError: huge\n    at TestContext.<anonymous> (test\\huge.test.js:{file.Length}:3)";

        string? where = FailureLocation.Describe(output, _root)?.Replace("\r\n", "\n");

        Assert.NotNull(where);
        Assert.Equal(Heading + "\n- test/huge.test.js line 16: assert.equal(huge(), true);", where);
        Assert.DoesNotContain("lines 1-16", where);
    }
}
