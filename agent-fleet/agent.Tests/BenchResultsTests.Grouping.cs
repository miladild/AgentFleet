namespace AgentFleet.Tests;

public sealed partial class BenchResultsTests
{
    [Fact]
    public async Task Runs_are_grouped_by_machine_and_model_and_listed_alphabetically()
    {
        BenchResultStore store = Store();
        await Import(store, Lines(
                Line(1, "slugify", "done", true, "example-node-b"),
                Line(2, "slugify", "done", true, "example-node-a"),
                Line(3, "semver-compare", "blocked", false, "example-node-a")),
            Run(("example-node-a", "model-alpha"), ("example-node-b", "model-beta")));

        BenchModelsResult result = store.Models(null, Now);

        Assert.Equal(new[] { "example-node-a", "example-node-b" }, result.Groups.Select(group => group.Node).ToArray());
        BenchModelGroup alpha = Group(result, "example-node-a", "model-alpha");
        Assert.Equal(2, alpha.Runs);
        Assert.Equal(1, alpha.DoneAndCorrect);
        Assert.Equal(new[] { "semver-compare", "slugify" }, alpha.Tasks);
        Assert.Equal(1, Group(result, "example-node-b", "model-beta").Runs);
    }

    [Fact]
    public async Task A_run_on_machines_with_different_models_is_mixed_under_its_own_key()
    {
        BenchResultStore store = Store();

        BenchImportResult result = await Import(store, Line(1, "slugify", "done", true, "example-node-a,example-node-b"),
            Run(("example-node-a", "model-alpha"), ("example-node-b", "model-beta")));

        Assert.Empty(result.Models);
        Assert.Equal(1, Group(store.Models(null, Now), "example-node-a,example-node-b", "mixed").Runs);
    }

    [Fact]
    public async Task A_run_on_several_machines_that_share_one_model_keeps_that_model()
    {
        BenchResultStore store = Store();

        BenchImportResult result = await Import(store, Line(1, "slugify", "done", true, "example-node-a,example-node-b"),
            Run(("example-node-a", "model-alpha"), ("example-node-b", "model-alpha")));

        Assert.Equal(["model-alpha"], result.Models);
        Assert.Equal(1, Group(store.Models(null, Now), "example-node-a,example-node-b", "model-alpha").Runs);
    }

    [Fact]
    public async Task A_machine_without_a_recorded_model_and_a_run_with_no_machine_are_both_not_recorded()
    {
        BenchResultStore store = Store();
        await Import(store, Lines(
                Line(1, "slugify", "done", true, "example-node-z"),
                Line(2, "slugify", "blocked", false, string.Empty)),
            Run(("example-node-a", "model-alpha")));

        BenchModelsResult result = store.Models(null, Now);

        Assert.Equal(1, Group(result, "example-node-z", "not recorded").Runs);
        Assert.Equal(1, Group(result, "not recorded", "not recorded").Runs);
    }

    [Fact]
    public async Task A_run_on_several_machines_where_only_some_have_a_known_model_is_not_recorded_and_never_guessed()
    {
        BenchResultStore store = Store();
        await Import(store, Line(1, "slugify", "done", true, "example-node-a,example-node-b"), Run(("example-node-a", "model-alpha")));

        BenchModelsResult result = store.Models(null, Now);

        Assert.Equal("not recorded", Assert.Single(result.Groups).Model);
    }

    [Fact]
    public async Task Groups_are_listed_alphabetically_whatever_their_counts_are()
    {
        BenchResultStore store = Store();
        // The machine that sorts first did the fewest runs, so a list ordered by count would put it last.
        await Import(store, Lines(
                Line(1, "slugify", "done", true, "example-node-a"),
                Line(2, "slugify", "done", true, "example-node-b"),
                Line(3, "slugify", "done", true, "example-node-b"),
                Line(4, "slugify", "done", true, "example-node-b")),
            Run(("example-node-a", "model-zulu"), ("example-node-b", "model-alpha")));

        BenchModelsResult result = store.Models(null, Now);

        Assert.Equal(["example-node-a", "example-node-b"], result.Groups.Select(group => group.Node).ToArray());
        Assert.Equal(1, result.Groups[0].Runs);
        Assert.Equal(3, result.Groups[1].Runs);
    }

    [Fact]
    public async Task The_models_map_names_the_models_when_the_run_record_has_no_machines_and_the_run_record_wins_otherwise()
    {
        BenchResultStore store = Store();
        var map = new Dictionary<string, string?> { ["example-node-a"] = "model-from-map" };
        // A batch whose backend could not be asked writes a run record with no machines.
        await Import(store, Line(1, "slugify", "done", true), RunStartedAt(Now.AddDays(-1)), map);
        await Import(store, Line(2, "slugify", "done", true), Run(("example-node-a", "model-from-run")), map);

        BenchModelsResult result = store.Models(null, Now);

        Assert.Equal(1, Group(result, "example-node-a", "model-from-map").Runs);
        Assert.Equal(1, Group(result, "example-node-a", "model-from-run").Runs);
    }
}
