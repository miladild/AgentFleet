namespace AgentFleet.Tests;

// An assertion that no code can make fail is found; an assertion that looks at a result is left alone.
public sealed class EmptyAssertionTestsTests
{
    private static IReadOnlyList<string> Find(string text, string path = "test/menu.test.ts") => EmptyAssertionTests.Find(new TestFileText(path, text));

    [Fact]
    public void Each_assertion_is_named_with_its_line_and_its_test()
    {
        const string text = """
            test("the arrow keys move the mark", () => {
              press("ArrowDown");
              assert.equal(marked(), 1);
            });
            test("the enter key adds the marked result", async () => {
              press("Enter");
              // We can't see the request here.
              assert.ok(true, "placeholder assertion - implementation needed");
            });
            it('keeps the focus', () => assert(true));
            """;

        Assert.Equal(
            ["test/menu.test.ts line 8: assert.ok(true, \"placeholder assertion - implementation needed\"); in test(\"the enter key adds the marked result\", async () =>",
             "test/menu.test.ts line 10: it('keeps the focus', () => assert(true));"], Find(text));
    }

    [Theory]
    [InlineData("assert(true);")]
    [InlineData("assert.ok( true );")]
    [InlineData("assert.ok(\n    true,\n    'later');")]
    [InlineData("assert.ok(true /* later */);")]
    [InlineData("assert.equal(true, true);")]
    [InlineData("assert.equal(1, 1, 'later');")]
    [InlineData("assert.strictEqual('open', 'open');")]
    [InlineData("assert.deepStrictEqual(null, null);")]
    [InlineData("expect(true).toBe(true);")]
    [InlineData("expect(2).toEqual(2);")]
    [InlineData("expect(true).toBeTruthy();")]
    // A call that throws fails the test without it, so it adds nothing here either.
    [InlineData("open();\n  assert.ok(true, 'did not throw');")]
    [InlineData("try { open(); } catch { assert.ok(true); }")]
    public void Each_form_is_found_once(string statement) => Assert.Single(Find("test('opens', () => {\n  " + statement + "\n});\n"));

    [Theory]
    [InlineData("assert.ok(trueCount(list));")]
    [InlineData("assert.ok(true === isOpen());")]
    [InlineData("assert.equal(isOpen(), true);")]
    [InlineData("assert.equal(true, isOpen());")]
    [InlineData("assert.equal(1, 10);")]
    [InlineData("assert.equal(1, 1 + extra);")]
    [InlineData("assert.equal('1', 1);")]
    [InlineData("assert.notEqual(1, 1);")]
    [InlineData("expect(isOpen()).toBe(true);")]
    [InlineData("expect(true).not.toBe(true);")]
    [InlineData("assert.fail('must not be reached');")]
    [InlineData("my.assert.ok(true);")]
    [InlineData("// assert.ok(true);")]
    [InlineData("/* expect(true).toBe(true); */")]
    [InlineData("assert.equal(first(), \"assert.ok(true)\");")]
    [InlineData("write(`\n  assert.ok(true);\n`);")]
    public void Assertions_that_can_fail_and_text_are_left_alone(string statement) =>
        Assert.Empty(Find("test('opens', () => {\n  " + statement + "\n});\n"));

    [Fact]
    public void Other_languages_are_not_read() => Assert.Empty(Find("assert(true)\n", "tests/test_menu.py"));

    [Fact]
    public void The_message_says_what_to_do()
    {
        string message = EmptyAssertionTests.Feedback(["test/menu.test.ts line 8: assert.ok(true);"]);

        Assert.Contains("test/menu.test.ts line 8: assert.ok(true);", message);
        Assert.Contains("Assert the result itself", message);
        Assert.Contains("fake fetch", message);
    }
}
