namespace AgentFleet.Tests;

// A comment that puts the behaviour off is found; a comment that explains a real test is left alone.
public sealed class PostponedTestsTests
{
    private static IReadOnlyList<string> Find(string text, string path = "test/menu.test.ts") => PostponedTests.Find(new TestFileText(path, text));

    [Fact]
    public void Each_comment_is_named_with_its_line()
    {
        const string text = """
            test("the menu supports keyboard navigation", () => {
              // We'll need to simulate the events.
              // The actual keyboard handling will be tested in integration tests
              // For now, just verify the structure is in place - this should fail until implemented
              assert.match(html, /tabindex/);
            });
            """;

        Assert.Equal(
            ["test/menu.test.ts line 3: // The actual keyboard handling will be tested in integration tests",
             "test/menu.test.ts line 4: // For now, just verify the structure is in place - this should fail until implemented"], Find(text));
    }

    [Theory]
    [InlineData("/* Key handling must be covered by\n * manual testing. */")]
    [InlineData("// the clicks can only be tested in a browser")]
    [InlineData("// this will be tested elsewhere")]
    [InlineData("// the keys should be verified by browser tests")]
    [InlineData("// the whole flow will be covered in the system tests")]
    [InlineData("run(); // just check that it exists for now")]
    [InlineData("// for now we only check the type")]
    public void Other_ways_to_put_it_off_are_found(string text) => Assert.Single(Find(text));

    [Theory]
    [InlineData("// The value will be checked by the server.")]
    [InlineData("// The whole flow is covered by the integration tests as well.")]
    [InlineData("// The limit will be tested in the next test.")]
    [InlineData("// The signature must be verified by the browser before the script runs.")]
    [InlineData("// The seal has to be checked and must be verified with the system key.")]
    [InlineData("// Handled later: a todo entry stays in the list until it is ticked.")]
    [InlineData("// Only check the first entry: the order of the others is free.")]
    [InlineData("// The clock stands still for now.\nadvance(10);\n// Just check the label.")]
    [InlineData("assert.equal(note, \"will be tested in integration tests\");")]
    [InlineData("const address = 'http://localhost'; assert.equal(text, `for now, just check`);")]
    public void Comments_of_real_tests_and_strings_are_left_alone(string text) => Assert.Empty(Find(text));

    [Fact]
    public void Python_comments_are_read_as_well()
    {
        Assert.Single(Find("def test_menu():\n    # For now, just check the type\n    assert menu\n", "tests/test_menu.py"));
        Assert.Empty(Find("def test_menu():\n    assert note == '# for now, just check'\n", "tests/test_menu.py"));
    }
}
