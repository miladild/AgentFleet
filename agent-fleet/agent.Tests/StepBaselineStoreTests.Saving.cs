using System.Text;

namespace AgentFleet.Tests;

public sealed partial class StepBaselineStoreTests
{
    // Every part survives a save and a load, and the paths come back as full paths.
    [Fact]
    public void A_saved_baseline_loads_with_every_part_and_full_paths()
    {
        Assert.True(_store.Save(PlanId, 1, _project, Baseline()));

        StepBaseline? loaded = Load(1, out string? whyNot);

        Assert.Null(whyNot);
        Assert.NotNull(loaded);
        Assert.Equal(StepFingerprint, loaded.StepFingerprint);
        Assert.Equal(Taken, loaded.TakenUtc);
        Assert.True(loaded.FilesAtStart.SetEquals(new HashSet<string>(PathComparer) { Full("src/a.ts"), Full("package.json") }));
        Assert.Equal("export const a = 0;\n", loaded.ContentAtStart[Full("src/a.ts")]);
        Assert.Equal(new[] { Full("src/new.ts") }, loaded.FilesToCreate);

        Assert.NotNull(loaded.Work);
        Assert.Equal("0123abcd0123abcd0123abcd0123abcd01234567", loaded.Work.Head);
        Assert.Equal("export const x = 1;\n", Encoding.UTF8.GetString(loaded.Work.Files[Full("src/x.ts")]));
        Assert.Equal("# notes\n", Encoding.UTF8.GetString(loaded.Work.Files[Full("notes.md")]));
        Assert.True(loaded.Work.Untracked.SetEquals(new HashSet<string>(PathComparer) { Full("src/x.ts") }));
        Assert.True(loaded.Work.Deleted.SetEquals(new HashSet<string>(PathComparer) { Full("old/removed.ts") }));
        Assert.True(loaded.Work.Uncaptured.SetEquals(new HashSet<string>(PathComparer) { Full("assets/big.bin") }));
    }

    // The first baseline stays; a second save for the same step is refused on disk.
    [Fact]
    public void A_second_save_for_the_same_step_does_not_replace_the_first()
    {
        Assert.True(_store.Save(PlanId, 1, _project, Baseline("first")));
        Assert.False(_store.Save(PlanId, 1, _project, Baseline("second")));

        StepBaseline? loaded = _store.Load(PlanId, 1, _project, "first", out string? whyNot);

        Assert.Null(whyNot);
        Assert.NotNull(loaded);
        Assert.Equal("first", loaded.StepFingerprint);
    }

    // A save leaves no temporary file behind, and the plan folder is removed whole.
    [Fact]
    public void A_save_leaves_no_temporary_file_behind()
    {
        Assert.True(_store.Save(PlanId, 1, _project, Baseline()));

        Assert.Empty(Directory.GetFiles(_plans, "*.tmp", SearchOption.AllDirectories));
        Assert.Empty(Directory.GetFiles(Path.Combine(StepFolder(1), "blobs"), "*.tmp"));
    }

    [Fact]
    public void Delete_plan_removes_that_plans_folder_and_no_other()
    {
        Assert.True(_store.Save(PlanId, 1, _project, Baseline()));
        Assert.True(_store.Save(PlanId, 2, _project, Baseline()));
        Assert.True(_store.Save(OtherPlanId, 1, _project, Baseline()));

        _store.DeletePlan(PlanId);

        Assert.False(Directory.Exists(Path.Combine(_plans, "step-baselines", PlanId)));
        Assert.NotNull(_store.Load(OtherPlanId, 1, _project, StepFingerprint, out _));
    }

    [Fact]
    public void Delete_removes_one_step_and_the_listing_follows()
    {
        Assert.True(_store.Save(PlanId, 1, _project, Baseline()));
        Assert.True(_store.Save(PlanId, 2, _project, Baseline()));

        _store.Delete(PlanId, 1);

        Assert.Equal(new[] { 2 }, _store.StepIds(PlanId).ToArray());
        Assert.Equal(new[] { PlanId }, _store.PlanIds().ToArray());
    }
}
