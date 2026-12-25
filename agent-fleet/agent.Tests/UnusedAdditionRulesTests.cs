namespace AgentFleet.Tests;

/// <summary>Which added names count as used: a mention anywhere outside the tests is enough, and names a web framework calls are left alone.</summary>
public sealed class UnusedAdditionRulesTests : ContextTestBase
{
    private string[] Unused(string file, string text, string? before, params (string Path, string Text)[] others)
    {
        foreach ((string path, string content) in others.Append((file, text)))
        {
            string full = Path.Combine(Root, "project", path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content);
        }

        return [.. UnusedAdditionRules.Unused(Path.Combine(Root, "project"), UnusedAdditionRules.NewNames(file, text, before)).Select(added => added.Name)];
    }

    [Theory]
    [InlineData("function openPanel() {}\n", "openPanel")]
    [InlineData("  const panelNode = 1;\n", "panelNode")]
    [InlineData("export async function loadAll() {}\n", "loadAll")]
    [InlineData("export class Panel {}\n", "Panel")]
    [InlineData("function openPanel() {}\nopenPanel();\n", null)]
    [InlineData("export default function Page() {}\n", null)]
    [InlineData("export async function GET() {}\n", null)]
    [InlineData("const id = 1;\n", null)]
    public void A_new_name_of_a_script_is_unused_when_only_its_declaration_holds_it(string text, string? unused) =>
        Assert.Equal(unused is null ? [] : [unused], Unused("src/board.js", text, before: ""));

    [Fact]
    public void A_name_that_was_there_before_is_not_an_addition() =>
        Assert.Empty(Unused("src/board.js", "function openPanel() { return 2; }\n", "function openPanel() {}\n"));

    [Fact]
    public void A_new_file_is_judged_whole_and_a_use_in_another_file_counts()
    {
        const string module = "export function format() {}\nexport function parse() {}\n";

        Assert.Equal(["parse"], Unused("src/price.ts", module, before: null, ("src/app.ts", "import { format } from './price';\nformat();\n")));
    }

    [Fact]
    public void A_use_in_a_test_alone_does_not_count() =>
        Assert.Equal(["format"], Unused("src/price.ts", "export function format() {}\n", null, ("test/price.test.ts", "format();\n")));

    [Theory]
    [InlineData("board.js", "document.querySelector('#detail-panel');", null)]
    [InlineData("style.css", "#detail-panel { color: red; }", null)]
    [InlineData("board.js", "document.querySelector('#detail-panel-title');", "detail-panel")]
    public void A_new_page_id_is_used_when_a_script_or_a_style_names_it(string file, string text, string? unused) =>
        Assert.Equal(unused is null ? [] : [unused], Unused("index.html", "<aside id=\"detail-panel\"></aside>", "", (file, text)));

    [Theory]
    [InlineData("src/board.js", true)]
    [InlineData("index.html", true)]
    [InlineData("test/board.test.js", false)]
    [InlineData("src/types.d.ts", false)]
    [InlineData("README.md", false)]
    [InlineData("node_modules/x/index.js", false)]
    public void Only_scripts_and_pages_of_the_project_itself_are_read(string file, bool read) => Assert.Equal(read, UnusedAdditionRules.Reads(file));
}
