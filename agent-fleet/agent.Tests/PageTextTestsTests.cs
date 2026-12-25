namespace AgentFleet.Tests;

// A test that is named after an event but only looks for words in the page is found; a test of markup or of running code is left alone.
public sealed class PageTextTestsTests
{
    private const string ReadsPage = "  const path = join(process.cwd(), \"src\", \"web\", \"index.html\");\n  const html = readFileSync(path, \"utf8\");\n";

    private static IReadOnlyList<string> Find(params string[] texts) =>
        PageTextTests.Find([.. texts.Select((text, index) => new TestFileText($"test/page{index}.test.ts", text))], ["src/web/menu.js", "src/web/index.html"]);

    private static string Test(string name, string body) => $"test(\"{name}\", async () => {{\n{body}}});\n";

    // The file runs the script in one test, so the rule has to judge each test by itself.
    [Fact]
    public void Tests_that_promise_events_and_only_read_the_page_are_found_beside_real_ones()
    {
        string text = "function load() { return new Function(\"document\", readFileSync(\"src/web/menu.js\", \"utf8\")); }\n" +
            Test("an entry has a label", "  const entry = load()(page);\n  assert.match(entry.label, /Tea/);\n") +
            Test("the menu supports keyboard navigation", "  const folder = makeFolder();\n  try {\n" + ReadsPage +
                "    assert.match(html, /id=\"menu\"/);\n    // The section holds the menu.\n    const section = html.match(/<section>[\\s\\S]*?<\\/section>/i);\n" +
                "    assert.ok(section, \"the section must exist\");\n    assert.match(html, /role=\"listbox\"|tabindex/i,\n      \"needs keys\");\n  } finally {\n    rmSync(folder);\n  }\n") +
            Test("live region exists for order announcements", ReadsPage + "  assert.match(html, /aria-live/i);\n");

        Assert.Equal(
            ["test/page0.test.ts line 6: test(\"the menu supports keyboard navigation\", async () =>",
             "test/page0.test.ts line 21: test(\"live region exists for order announcements\", async () =>"], Find(text));
    }

    [Theory]
    [InlineData("  assert.ok(/onclick/.test(html));\n")]
    [InlineData("  assert.ok(html.includes(\"onclick\"));\n")]
    [InlineData("  expect(html).toMatch(/onclick/);\n")]
    public void Each_way_to_look_for_words_counts(string assertion) =>
        Assert.Single(Find(Test("clicking the button opens the menu", ReadsPage + assertion)));

    [Fact]
    public void A_page_read_once_for_all_tests_counts() =>
        Assert.Single(Find("const html = await readFile(new URL(\"../src/web/index.html\", import.meta.url), \"utf8\");\n" +
            Test("the arrow keys move the selection", "  assert.match(html, /tabindex/);\n")));

    [Theory]
    [InlineData("the search box has a visible label", ReadsPage + "  assert.match(html, /<label for=\"search\"/);\n")]
    [InlineData("entries are focusable", ReadsPage + "  assert.match(html, /tabindex=\"0\"/);\n")]
    [InlineData("the page has a live region", ReadsPage + "  assert.match(html, /aria-live=\"polite\"/);\n")]
    [InlineData("keyboard focus is visible", "  const css = readFileSync(\"src/web/style.css\", \"utf8\");\n  assert.match(css, /:focus-visible/);\n")]
    [InlineData("arrow keys move the selection", ReadsPage + "  const page = open(html);\n  page.press(\"ArrowDown\");\n  assert.equal(page.selected, 1);\n")]
    [InlineData("arrow keys move the selection", ReadsPage + "  assert.match(html, /menu/);\n  assert.equal(await selectedAfter(html, \"ArrowDown\"), 1);\n")]
    [InlineData("clicking saves the page", "  const html = readFileSync(join(folder, \"index.html\"), \"utf8\");\n  assert.match(html, /saved/);\n")]
    [InlineData("the help page lists the keyboard shortcuts", ReadsPage + "  assert.match(html, /Ctrl\\+S/);\n")]
    [InlineData("the help page explains what clicking an entry does", ReadsPage + "  assert.match(html, /opens the entry/);\n")]
    [InlineData("the build puts the keyboard script into the page",
        "  execFileSync(process.execPath, [\"scripts/build.mjs\"]);\n" + ReadsPage + "  assert.match(html, /addEventListener/);\n")]
    [InlineData("clicking shows the entry", "  const html = await render();\n  assert.match(html, /Tea/);\n")]
    public void Markup_style_and_running_code_are_left_alone(string name, string body) => Assert.Empty(Find(Test(name, body)));

    [Fact]
    public void A_markup_test_may_stay_beside_a_test_that_causes_the_event()
    {
        string markup = Test("live region exists for announcements", ReadsPage + "  assert.match(html, /aria-live/);\n");
        string runs = Test("speaks at most once per 10 s", "  const page = load();\n  page.tick();\n  assert.equal(page.liveRegion.textContent, \"Tea 2.10\");\n");

        Assert.Single(Find(markup));
        Assert.Empty(Find(markup + runs));
        Assert.Empty(Find(markup, runs));
    }

    [Fact]
    public void The_feedback_names_the_test_and_how_to_cause_an_event()
    {
        string feedback = PageTextTests.Feedback(["test/page.test.ts line 3: test(\"arrow keys\""]);

        Assert.Contains("test/page.test.ts line 3", feedback);
        Assert.Contains("addEventListener", feedback);
    }
}
