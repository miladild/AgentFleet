namespace AgentFleet.Tests;

// A new test that imports names from a classic browser script can never pass; every case that might pass is left alone.
public sealed class ClassicScriptsTests
{
    private const string Script = "src/web/board.js";
    private const string PageFile = "src/web/index.html";
    private const string RunningTest = "test/board.test.ts";
    private const string ModulePackage = """{ "type": "module" }""";
    private const string ClassicPage = "<!-- <script type=\"module\" src=\"board.js\"></script> -->\n<script src=\"board.js?v=2\"></script>";
    private const string RunsScript = "vm.runInContext(readFileSync(new URL('../src/web/board.js', import.meta.url), 'utf8'), context);";
    private const string ImportsLabel = "const board = await import('../src/web/board.js');\nassert.ok(board.cardLabel);";

    // A module package with a classic script, the page that loads it and a test that runs its text. A null text leaves the file out.
    private static Dictionary<string, string?> Project(params (string Path, string? Text)[] changes)
    {
        var files = new Dictionary<string, string?>
        {
            ["package.json"] = ModulePackage,
            [Script] = "const cards = new Map();\nfunction cardFor(symbol) { return cards.get(symbol); }\n",
            [PageFile] = ClassicPage,
            [RunningTest] = RunsScript
        };
        foreach ((string path, string? text) in changes) files[path] = text;
        return files;
    }

    private static ClassicScript[] Find(Dictionary<string, string?> files, string test = ImportsLabel, params string[] planned)
    {
        string root = ScratchPaths.Unique("fleet-classic-script-");
        ClassicScript[] found = [];
        ScratchProject.Run(root, () =>
        {
            foreach ((string path, string? text) in files)
            {
                if (text is null) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(root, path))!);
                File.WriteAllText(Path.Combine(root, path), text);
            }

            const string newTest = "test/label.test.ts";
            var project = new ClassicScriptProject(root, planned, [newTest]);
            found = [.. ClassicScripts.ImportedBy(project, new TestFileText(newTest, test))];
        });
        return found;
    }

    [Theory]
    [InlineData(ImportsLabel)]
    [InlineData("import { cardLabel } from '../src/web/board.js';")]
    [InlineData("import {\n  cardLabel,\n  cardFor\n} from \"../src/web/board.js\";")]
    [InlineData("import * as board from '../src/web/board.js';")]
    [InlineData("const { cardLabel } = await import('../src/web/board.js');")]
    [InlineData("const label = (await import('../src/web/board.js')).cardLabel;")]
    [InlineData("const label = (await import('../src/web/board.js') as any).cardLabel;")]
    [InlineData("const board: any = await import(new URL('../src/web/board.js', import.meta.url).href);\nboard?.cardLabel(1);")]
    [InlineData("const board = await import('../src/web/board.js');\n(board as any).cardLabel(1);")]
    [InlineData("const board = await import('../src/web/board.js');\nconst { cardLabel } = board;")]
    public void A_test_that_imports_names_from_a_classic_script_is_found(string test) =>
        Assert.Equal(new ClassicScript(Script, PageFile, RunningTest), Assert.Single(Find(Project(), test)));

    [Theory]
    [InlineData("await import('../src/web/board.js');\nassert.ok(globalThis.board);")]
    [InlineData("import '../src/web/board.js';\nassert.ok(globalThis.board);")]
    [InlineData("const loaded = await import('../src/web/board.js');\nassert.ok(loaded);")]
    [InlineData("import type { Board } from '../src/web/board.js';")]
    [InlineData("// import { cardLabel } from '../src/web/board.js';")]
    [InlineData("import { cardLabel } from '../src/web/cardLabel.js';")]
    [InlineData("import { board } from 'board.js';")]
    [InlineData(ImportsLabel + "\n" + RunsScript)]
    [InlineData(RunsScript)]
    public void A_test_that_could_pass_is_left_alone(string test) => Assert.Empty(Find(Project(), test));

    [Theory]
    [InlineData(Script, "export function cardFor() {}")]
    [InlineData(Script, "import { price } from './price.js';\nprice();")]
    [InlineData(Script, null)]
    [InlineData(PageFile, "<script type=\"module\" src=\"board.js\"></script>")]
    [InlineData(PageFile, "<script type=\"module\">import './board.js';</script>")]
    [InlineData("src/web/main.js", "import {\n  a\n} from './board.js';")]
    [InlineData("package.json", "{ }")]
    [InlineData("package.json", """{ "type": "commonjs" }""")]
    [InlineData("package.json", """{ "type": "module", "devDependencies": { "vite": "^6.0.0" } }""")]
    [InlineData("package.json", """{ "type": "module", "scripts": { "build": "npx esbuild src/web/board.js --bundle" } }""")]
    public void A_script_that_is_or_may_be_a_module_is_left_alone(string path, string? text) =>
        Assert.Empty(Find(Project((path, text))));

    [Theory]
    [InlineData("mjs")]
    [InlineData("cjs")]
    public void A_script_whose_name_says_what_it_is_is_left_alone(string extension) =>
        Assert.Empty(Find(Project(($"src/web/board.{extension}", "const a = 1;"), (PageFile, $"<script src=\"board.{extension}\"></script>")),
            ImportsLabel.Replace("board.js", $"board.{extension}")));

    [Fact]
    public void A_page_or_a_test_that_runs_the_text_is_enough_to_show_a_classic_script()
    {
        Assert.Equal(new ClassicScript(Script, PageFile, null), Assert.Single(Find(Project((RunningTest, null)))));
        Assert.Equal(new ClassicScript(Script, null, RunningTest), Assert.Single(Find(Project((PageFile, null)))));
        Assert.Empty(Find(Project((PageFile, null), (RunningTest, null))));
    }

    [Theory]
    [InlineData("const run = new Function(readFileSync(join(root, 'src', 'web', 'board.js'), 'utf8'));", true)]
    [InlineData("eval(readFileSync(`${root}/src/web/board.js`, 'utf8'));", true)]
    [InlineData("assert.match(readFileSync('src/web/board.js', 'utf8'), /cards/);", false)]
    [InlineData("vm.runInContext(readFileSync('src/web/other/board.js', 'utf8'), context);", false)]
    public void An_existing_test_counts_only_when_it_runs_the_text_of_the_script(string test, bool counts) =>
        Assert.Equal(counts, Find(Project((PageFile, null), (RunningTest, test))).Length == 1);

    [Fact]
    public void A_page_that_the_plan_changes_may_load_the_script_as_a_module()
    {
        Assert.Empty(Find(Project((RunningTest, null)), ImportsLabel, Script, PageFile));
        Assert.Single(Find(Project(), ImportsLabel, Script, PageFile));
    }

    [Fact]
    public void The_feedback_names_the_script_the_reason_and_the_test_to_follow()
    {
        string feedback = ClassicScripts.Feedback([("test/label.test.ts", new ClassicScript(Script, PageFile, RunningTest))]);

        Assert.Contains("test/label.test.ts imports src/web/board.js", feedback);
        Assert.Contains("src/web/index.html loads it with a plain script tag, test/board.test.ts runs its text", feedback);
        Assert.Contains("the way test/board.test.ts does", feedback);
        Assert.Contains("new module file", feedback);
        Assert.Contains("keep the listeners", feedback);
        Assert.Contains("with node:vm", ClassicScripts.Advice(new ClassicScript(Script, PageFile, null)));
    }
}
