using System.Text.Json.Nodes;

namespace AgentFleet.Tests;

public sealed partial class StepBaselineStoreTests
{
    [Theory]
    [InlineData("")]
    [InlineData("../plan")]
    [InlineData("0123456789ABCDEF0123456789ABCDEF")]
    [InlineData("0123456789abcdef0123456789abcde")]
    [InlineData("0123456789abcdef0123456789abcdef/..")]
    public void An_invalid_plan_id_saves_nothing_and_throws_nothing(string planId)
    {
        Assert.False(_store.Save(planId, 1, _project, Baseline()));
        Assert.Null(_store.Load(planId, 1, _project, StepFingerprint, out string? whyNot));
        Assert.False(string.IsNullOrWhiteSpace(whyNot));
        Assert.False(_store.SaveStopMark(planId, 1, "fingerprint"));
        Assert.Null(_store.TakeStopMark(planId, 1));
        _store.Delete(planId, 1);
        _store.DeletePlan(planId);

        Assert.False(Directory.Exists(Path.Combine(_plans, "step-baselines")));
    }

    [Fact]
    public void A_step_id_below_one_saves_nothing()
    {
        Assert.False(_store.Save(PlanId, 0, _project, Baseline()));
        Assert.False(_store.SaveStopMark(PlanId, 0, "fingerprint"));

        Assert.False(Directory.Exists(Path.Combine(_plans, "step-baselines")));
    }

    [Fact]
    public void A_path_outside_the_project_is_not_saved()
    {
        var outside = new StepBaseline(
            StepFingerprint,
            Taken,
            new HashSet<string>(PathComparer) { Path.GetFullPath(Path.Combine(_base, "outside.txt")) },
            new Dictionary<string, string>(PathComparer),
            [],
            null);

        Assert.False(_store.Save(PlanId, 1, _project, outside));
        Assert.False(File.Exists(BaselinePath(1)));
    }

    // A stored path is untrusted: none may make a read or a write leave the project folder.
    [Theory]
    [MemberData(nameof(EscapingPaths))]
    public void A_stored_path_that_leaves_the_project_makes_the_whole_baseline_absent(string storedPath)
    {
        Assert.True(_store.Save(PlanId, 1, _project, Baseline()));
        EditBaseline(1, json => json["filesAtStart"]!.AsArray()[0] = JsonValue.Create(storedPath));

        Assert.Null(Load(1, out string? whyNot));
        Assert.False(string.IsNullOrWhiteSpace(whyNot));
    }

    [Fact]
    public void A_plain_nested_path_still_loads()
    {
        Assert.True(_store.Save(PlanId, 1, _project, Baseline()));

        StepBaseline? loaded = Load(1, out string? whyNot);

        Assert.Null(whyNot);
        Assert.Contains(Full("src/a.ts"), loaded!.FilesAtStart);
    }

    [Theory]
    [MemberData(nameof(BadBlobNames))]
    public void A_blob_name_that_is_not_a_sha256_makes_the_whole_baseline_absent(string blobName)
    {
        Assert.True(_store.Save(PlanId, 1, _project, Baseline()));
        EditBaseline(1, json => json["work"]!["files"]!.AsObject()["src/x.ts"] = JsonValue.Create(blobName));

        Assert.Null(Load(1, out string? whyNot));
        Assert.False(string.IsNullOrWhiteSpace(whyNot));
    }
}
