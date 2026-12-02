using System.Reflection;
using System.Text.Json;

namespace AgentFleet.Tests;

public sealed partial class BenchResultsTests
{
    [Fact]
    public async Task A_done_plan_whose_hidden_tests_failed_is_a_false_accept_whatever_the_line_says()
    {
        BenchResultStore store = Store();
        // This line claims no false accept. The import works the flag out from the status and the hidden tests instead.
        string claimsNoFalseAccept = "{\"planId\":\"" + Plan(2) + "\",\"task\":\"slugify\",\"status\":\"done\",\"hiddenPass\":false," +
            "\"falseAccept\":false,\"models\":\"example-node-a\"}";
        await Import(store, Lines(Line(1, "slugify", "done", true), claimsNoFalseAccept), Run(("example-node-a", "model-alpha")));

        BenchModelGroup group = Group(store.Models(null, Now), "example-node-a", "model-alpha");
        Assert.Equal(2, group.Runs);
        Assert.Equal(1, group.FalseAccepts);
        Assert.Equal(1, group.DoneAndCorrect);
    }

    [Fact]
    public async Task Four_runs_are_too_few_to_judge_and_five_are_not()
    {
        BenchResultStore store = Store();
        string run = Run(("example-node-a", "model-alpha"));
        await Import(store, Lines(Enumerable.Range(1, 4).Select(number => Line(number, "slugify", "done", true)).ToArray()), run);

        BenchModelGroup four = Group(store.Models(null, Now), "example-node-a", "model-alpha");
        Assert.Equal(4, four.Runs);
        Assert.True(four.TooFew);

        await Import(store, Line(5, "slugify", "done", true), run);

        BenchModelGroup five = Group(store.Models(null, Now), "example-node-a", "model-alpha");
        Assert.Equal(5, five.Runs);
        Assert.False(five.TooFew);
    }

    [Fact]
    public async Task Parked_timed_out_and_errored_runs_are_counted_on_their_own()
    {
        BenchResultStore store = Store();

        await Import(store, Lines(
                Line(1, "slugify", "blocked", false, parked: 2),
                Line(2, "slugify", "not-started", false, timedOut: true, error: "The backend did not answer."),
                Line(3, "slugify", "done", true)),
            Run(("example-node-a", "model-alpha")));

        BenchModelGroup group = Group(store.Models(null, Now), "example-node-a", "model-alpha");
        Assert.Equal(3, group.Runs);
        Assert.Equal(1, group.Parked);
        Assert.Equal(1, group.TimedOut);
        Assert.Equal(1, group.Errors);
        Assert.Equal(1, group.DoneAndCorrect);
        Assert.Equal(0, group.FalseAccepts);
    }

    [Fact]
    public async Task The_days_filter_counts_only_runs_that_started_inside_the_window()
    {
        BenchResultStore store = Store();
        await Import(store, Line(1, "slugify", "done", true), RunStartedAt(Now.AddDays(-10), ("example-node-a", "model-alpha")));
        await Import(store, Line(2, "slugify", "done", true), RunStartedAt(Now.AddDays(-2), ("example-node-a", "model-alpha")));
        // No run record: the import time is the only time there is.
        await Import(store, Line(3, "slugify", "done", true), models: new Dictionary<string, string?> { ["example-node-a"] = "model-alpha" });

        Assert.Equal(3, Group(store.Models(null, Now), "example-node-a", "model-alpha").Runs);
        Assert.Equal(2, Group(store.Models(7, Now), "example-node-a", "model-alpha").Runs);
        Assert.Equal(1, Group(store.Models(1, Now), "example-node-a", "model-alpha").Runs);
        Assert.Equal(3, store.Models(1, Now).Imports.Count);
    }

    [Fact]
    public void With_no_imports_the_answer_is_empty_lists()
    {
        BenchModelsResult result = Store().Models(null, Now);

        Assert.Empty(result.Groups);
        Assert.Empty(result.Imports);
        string json = JsonSerializer.Serialize(result, Web);
        Assert.Contains("\"groups\":[]", json);
        Assert.Contains("\"imports\":[]", json);
    }

    [Fact]
    public async Task The_answer_has_no_speed_fraction_or_ranking_field()
    {
        BenchResultStore store = Store();
        await Import(store, Line(1, "slugify", "done", true), Run(("example-node-a", "model-alpha")));
        string[] forbidden = ["minute", "speed", "token", "rank", "fraction", "percent", "ratio", "score", "second"];

        string json = JsonSerializer.Serialize(store.Models(null, Now), Web);

        foreach (string word in forbidden)
        {
            Assert.DoesNotContain(word, json, StringComparison.OrdinalIgnoreCase);
        }

        foreach (Type type in new[] { typeof(BenchModelsResult), typeof(BenchModelGroup), typeof(BenchImportSummary) })
        {
            foreach (PropertyInfo property in type.GetProperties())
            {
                foreach (string word in forbidden)
                {
                    Assert.DoesNotContain(word, property.Name, StringComparison.OrdinalIgnoreCase);
                }
            }
        }
    }
}
