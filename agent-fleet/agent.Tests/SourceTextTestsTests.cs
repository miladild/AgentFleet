namespace AgentFleet.Tests;

public sealed class SourceTextTestsTests
{
    private static IReadOnlyList<string> Find(string text) =>
        SourceTextTests.Find(new TestFileText("test/board.test.ts", text), ["src/web/board.js", "src/web/style.css", "test/board.test.ts", "build.js"]);

    [Theory]
    [InlineData("const text = readFileSync('src/web/board.js', 'utf-8');\nassert.ok(text.includes('flash') && text.includes('setTimeout'));")]
    [InlineData("const path = join(process.cwd(), \"src/web/board.js\");\nconst text = readFileSync(path, \"utf-8\");\nassert.match(text, /flash/);")]
    [InlineData("const text: string = await fs.readFile(join(root, 'src', 'web', 'board.js'), 'utf8');\nassert.ok(/flash/.test(text));")]
    [InlineData("const text = readFileSync('src/web/board.js', 'utf8')\nassert.ok(text.includes('flash'))\nassert.ok(text.includes('timer'))")]
    [InlineData("const text = await readFile(new URL('../src/web/board.js', import.meta.url), 'utf8');\nexpect(text).toContain('flash');")]
    public void A_test_that_only_looks_for_words_in_a_script_of_the_plan_is_found(string text) =>
        Assert.Equal($"test/board.test.ts line {(text.Contains("path =") ? 2 : 1)} reads src/web/board.js", Assert.Single(Find(text)));

    [Fact]
    public void Each_test_is_judged_by_itself_and_a_comment_is_not_code()
    {
        const string text = """
            test("a", () => {
              const file = "src/web/board.js";
              const text = readFileSync(file, "utf8");
              assert.ok(text.includes("flash"));
            });
            // const text = readFileSync("src/web/board.js", "utf8"); text.includes("x");
            test("b", () => {
              const file = "src/web/style.css";
              const text = readFileSync(file, "utf8");
              assert.ok(text.includes("flash"));
            });
            """;

        Assert.Equal(["test/board.test.ts line 3 reads src/web/board.js"], Find(text));
    }

    [Theory]
    [InlineData("const text = readFileSync('src/web/board.js', 'utf8');\nconst flash = runInNewContext(text.match(/function flash[^]*?\\n}/)[0]);")]
    [InlineData("const text = readFileSync('src/web/board.js', 'utf8');\nassert.ok(text.includes('flash'));\nload(text);")]
    [InlineData("const text = readFileSync('src/web/board.js', 'utf8');\nconst fn = text.match(/function flash[^]*?\\n}/)[0];\nawait import('data:text/javascript,' + fn);")]
    [InlineData("import { execFileSync } from 'node:child_process';\nconst text = readFileSync('src/web/board.js', 'utf8');\nassert.ok(text.includes('flash'));")]
    [InlineData("const text = readFileSync('src/web/board.js', 'utf8')\nload(text);\nassert.ok(text.includes('flash'));")]
    [InlineData("const text = readFileSync(join(folder, 'build.js'), 'utf8');\nassert.match(text, /port/);")]
    [InlineData("const text = readFileSync('src/web/other.js', 'utf8');\nassert.ok(text.includes('flash'));")]
    [InlineData("const text = readFileSync(join(folder, 'board.js'), 'utf8');\nassert.ok(text.includes('flash'));")]
    [InlineData("const saved = JSON.parse(readFileSync(file, 'utf8'));\nassert.deepEqual(saved, []);")]
    [InlineData("const { flash } = await import('../src/web/board.js');\nassert.equal(flash(1), true);")]
    public void A_test_that_runs_the_code_or_reads_something_else_is_left_alone(string text) => Assert.Empty(Find(text));

    [Theory]
    [InlineData("writeFileSync(copy, readFileSync(source, 'utf8'), 'utf8');")]
    [InlineData("await writeFile(copy, await readFile(source, 'utf8'));")]
    [InlineData("copyFileSync(source, copy);")]
    [InlineData("copyFileSync('src/web/board.js', copy);")]
    public void A_copy_of_the_script_is_the_script(string copying) =>
        Assert.Equal("test/board.test.ts line 4 reads src/web/board.js", Assert.Single(Find(
            "const source = join(process.cwd(), 'src', 'web', 'board.js');\nconst copy = join(folder, 'board.js');\n" + copying +
            "\nconst text = readFileSync(copy, 'utf8');\nassert.ok(text.includes('flash'));")));

    [Fact]
    public void A_file_that_the_test_wrote_itself_is_left_alone() =>
        Assert.Empty(Find("const copy = join(folder, 'board.js');\nwriteFileSync(copy, build('x'));\nconst text = readFileSync(copy, 'utf8');\nassert.ok(text.includes('flash'));"));

    [Fact]
    public void Another_language_is_not_judged() =>
        Assert.Empty(SourceTextTests.Find(new TestFileText("tests/test_board.py", "const text = readFileSync('src/web/board.js'); text.includes('x');"), ["src/web/board.js"]));
}
