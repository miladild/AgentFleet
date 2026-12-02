using System.Text;

namespace AgentFleet.Tests;

public sealed partial class StepBaselineStoreTests
{
    // A damaged file reads as absent, with a reason.
    [Fact]
    public void Corrupt_json_loads_as_absent_with_a_reason()
    {
        Assert.True(_store.Save(PlanId, 1, _project, Baseline()));
        File.WriteAllText(BaselinePath(1), "{ this is not json");

        Assert.Null(Load(1, out string? whyNot));
        Assert.False(string.IsNullOrWhiteSpace(whyNot));
    }

    [Fact]
    public void An_unknown_version_loads_as_absent_with_a_reason()
    {
        Assert.True(_store.Save(PlanId, 1, _project, Baseline()));
        EditBaseline(1, json => json["version"] = 2);

        Assert.Null(Load(1, out string? whyNot));
        Assert.NotNull(whyNot);
        Assert.Contains("version", whyNot);
    }

    [Fact]
    public void A_step_fingerprint_mismatch_loads_as_absent_with_a_reason()
    {
        Assert.True(_store.Save(PlanId, 1, _project, Baseline("edited step")));

        StepBaseline? loaded = Load(1, out string? whyNot);

        Assert.Null(loaded);
        Assert.False(string.IsNullOrWhiteSpace(whyNot));
    }

    // A blob whose bytes changed, or that is missing, puts its path in Uncaptured and keeps the rest.
    [Fact]
    public void A_blob_whose_bytes_changed_moves_its_path_to_uncaptured_and_keeps_the_rest()
    {
        Assert.True(_store.Save(PlanId, 1, _project, Baseline()));
        File.WriteAllText(BlobPath(1, Encoding.UTF8.GetBytes("export const x = 1;\n")), "tampered");

        StepBaseline? loaded = Load(1, out string? whyNot);

        Assert.Null(whyNot);
        Assert.NotNull(loaded?.Work);
        Assert.False(loaded.Work.Files.ContainsKey(Full("src/x.ts")));
        Assert.Contains(Full("src/x.ts"), loaded.Work.Uncaptured);
        Assert.Contains(Full("assets/big.bin"), loaded.Work.Uncaptured);
        Assert.Equal("# notes\n", Encoding.UTF8.GetString(loaded.Work.Files[Full("notes.md")]));
        Assert.Equal("export const a = 0;\n", loaded.ContentAtStart[Full("src/a.ts")]);
    }

    [Fact]
    public void A_missing_blob_moves_its_path_to_uncaptured()
    {
        Assert.True(_store.Save(PlanId, 1, _project, Baseline()));
        File.Delete(BlobPath(1, Encoding.UTF8.GetBytes("export const x = 1;\n")));

        StepBaseline? loaded = Load(1, out string? whyNot);

        Assert.Null(whyNot);
        Assert.NotNull(loaded?.Work);
        Assert.False(loaded.Work.Files.ContainsKey(Full("src/x.ts")));
        Assert.Contains(Full("src/x.ts"), loaded.Work.Uncaptured);
    }
}
