using System.Text.Json.Nodes;

namespace AgentFleet.Tests;

public sealed partial class StepBaselineStoreTests
{
    [Fact]
    public void A_path_through_a_link_inside_the_project_is_not_saved()
    {
        string through = CreateSecretLink();
        var baseline = new StepBaseline(
            StepFingerprint,
            Taken,
            new HashSet<string>(PathComparer) { Full(through) },
            new Dictionary<string, string>(PathComparer),
            [],
            null);

        Assert.False(_store.Save(PlanId, 1, _project, baseline));
        Assert.False(File.Exists(BaselinePath(1)));
    }

    [Theory]
    [InlineData("untracked")]
    [InlineData("deleted")]
    [InlineData("uncaptured")]
    public void A_path_through_a_link_in_a_work_set_is_not_saved(string set)
    {
        string through = CreateSecretLink();
        var linked = new HashSet<string>(PathComparer) { Full(through) };
        var work = new PlanTools.WorkSnapshot(
            "0123abcd0123abcd0123abcd0123abcd01234567",
            new Dictionary<string, byte[]>(PathComparer),
            set == "untracked" ? linked : new HashSet<string>(PathComparer),
            set == "deleted" ? linked : new HashSet<string>(PathComparer),
            set == "uncaptured" ? linked : new HashSet<string>(PathComparer));
        var baseline = new StepBaseline(
            StepFingerprint,
            Taken,
            new HashSet<string>(PathComparer),
            new Dictionary<string, string>(PathComparer),
            [],
            work);

        Assert.False(_store.Save(PlanId, 1, _project, baseline));
        Assert.False(File.Exists(BaselinePath(1)));
    }

    [Fact]
    public void A_stored_path_through_a_link_inside_the_project_is_refused_on_load()
    {
        string through = CreateSecretLink();
        Assert.True(_store.Save(PlanId, 1, _project, Baseline()));
        EditBaseline(1, json => json["filesAtStart"]!.AsArray()[0] = JsonValue.Create(through));

        Assert.Null(Load(1, out string? whyNot));
        Assert.False(string.IsNullOrWhiteSpace(whyNot));
    }
}
