namespace AgentFleet.Tests;

public sealed partial class BenchResultsTests
{
    [Fact]
    public async Task Delete_removes_one_import_and_leaves_the_others_and_unreadable_lines_in_place()
    {
        BenchResultStore store = Store();
        string run = Run(("example-node-a", "model-alpha"));
        await Import(store, Line(1, "slugify", "done", true), run, label: "first");
        await Import(store, Line(2, "slugify", "done", true), run, label: "second");
        File.AppendAllText(StoreFile, "{ a line this version cannot read\n");
        string firstId = store.Models(null, Now).Imports.Single(summary => summary.Label == "first").ImportId;

        Assert.Equal(1, store.Delete(firstId));

        BenchModelsResult result = store.Models(null, Now);
        Assert.Equal("second", Assert.Single(result.Imports).Label);
        Assert.Equal(1, Group(result, "example-node-a", "model-alpha").Runs);
        Assert.Contains("a line this version cannot read", File.ReadAllText(StoreFile));
        Assert.Null(store.Delete(firstId));
        Assert.Null(store.Delete("no-such-import"));
    }

    [Fact]
    public async Task The_store_only_appends_and_a_new_instance_reads_what_an_earlier_one_wrote()
    {
        string run = Run(("example-node-a", "model-alpha"));
        await Import(Store(), Line(1, "slugify", "done", true), run);
        string before = File.ReadAllText(StoreFile);

        await Import(Store(), Line(2, "slugify", "done", true), run);

        Assert.StartsWith(before, File.ReadAllText(StoreFile));
        Assert.Equal(2, Group(Store().Models(null, Now), "example-node-a", "model-alpha").Runs);
    }

    [Fact]
    public async Task A_line_cut_short_by_an_interrupted_write_does_not_swallow_the_next_run()
    {
        string run = Run(("example-node-a", "model-alpha"));
        await Import(Store(), Line(1, "slugify", "done", true), run);
        File.WriteAllText(StoreFile, File.ReadAllText(StoreFile).TrimEnd('\n'));

        await Import(Store(), Line(2, "slugify", "done", true), run);

        Assert.Equal(2, Group(Store().Models(null, Now), "example-node-a", "model-alpha").Runs);
    }
}
