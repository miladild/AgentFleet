namespace AgentFleet.Tests;

public sealed class StepStartSnapshotsTests
{
    private static PlanTools.WorkSnapshot Snapshot(string head) =>
        new(head, new Dictionary<string, byte[]>(), new HashSet<string>(), new HashSet<string>(), new HashSet<string>());

    [Fact]
    public void The_first_files_recorded_for_a_step_are_kept_and_a_later_record_is_ignored()
    {
        var snapshots = new StepStartSnapshots();

        snapshots.AddFilesAtStart("plan-a", 1, new HashSet<string> { "src/first.cs" });
        snapshots.AddFilesAtStart("plan-a", 1, new HashSet<string> { "src/second.cs" });

        Assert.Equal(["src/first.cs"], snapshots.FilesAtStart("plan-a", 1)!.ToArray());
    }

    [Fact]
    public void The_first_content_recorded_for_a_step_is_kept_and_a_later_record_is_ignored()
    {
        var snapshots = new StepStartSnapshots();

        snapshots.AddContentAtStart("plan-a", 1, new Dictionary<string, string> { ["src/a.cs"] = "old\n" });
        snapshots.AddContentAtStart("plan-a", 1, new Dictionary<string, string> { ["src/a.cs"] = "new\n" });

        Assert.Equal("old\n", snapshots.ContentAtStart("plan-a", 1)!["src/a.cs"]);
    }

    [Fact]
    public void The_first_files_to_create_recorded_for_a_step_are_kept_and_a_later_record_is_ignored()
    {
        var snapshots = new StepStartSnapshots();

        snapshots.AddFilesToCreate("plan-a", 1, ["src/new.cs"]);
        snapshots.AddFilesToCreate("plan-a", 1, ["src/other.cs"]);

        Assert.Equal(["src/new.cs"], snapshots.FilesToCreate("plan-a", 1)!);
    }

    [Fact]
    public void The_first_work_snapshot_recorded_for_a_step_is_kept_and_a_later_record_is_ignored()
    {
        var snapshots = new StepStartSnapshots();

        snapshots.AddWorkSnapshot("plan-a", 1, Snapshot("first"));
        snapshots.AddWorkSnapshot("plan-a", 1, Snapshot("second"));

        Assert.Equal("first", snapshots.WorkSnapshotAt("plan-a", 1)!.Head);
    }

    [Fact]
    public void Each_plan_and_each_step_keeps_its_own_record()
    {
        var snapshots = new StepStartSnapshots();

        snapshots.AddWorkSnapshot("plan-a", 1, Snapshot("a-1"));
        snapshots.AddWorkSnapshot("plan-a", 2, Snapshot("a-2"));
        snapshots.AddWorkSnapshot("plan-b", 1, Snapshot("b-1"));

        Assert.Equal("a-1", snapshots.WorkSnapshotAt("plan-a", 1)!.Head);
        Assert.Equal("a-2", snapshots.WorkSnapshotAt("plan-a", 2)!.Head);
        Assert.Equal("b-1", snapshots.WorkSnapshotAt("plan-b", 1)!.Head);
        Assert.Null(snapshots.WorkSnapshotAt("plan-b", 2));
    }

    [Fact]
    public void Each_kind_of_record_is_separate_for_the_same_step()
    {
        var snapshots = new StepStartSnapshots();

        snapshots.AddFilesToCreate("plan-a", 1, ["src/new.cs"]);

        Assert.Null(snapshots.FilesAtStart("plan-a", 1));
        Assert.Null(snapshots.ContentAtStart("plan-a", 1));
        Assert.Null(snapshots.WorkSnapshotAt("plan-a", 1));
        Assert.Equal(["src/new.cs"], snapshots.FilesToCreate("plan-a", 1)!);
    }

    [Fact]
    public void Removing_one_plan_keeps_other_plans_and_every_map_other_than_work_snapshots()
    {
        var snapshots = new StepStartSnapshots();
        snapshots.AddFilesAtStart("plan", 1, new HashSet<string> { "src/a.cs" });
        snapshots.AddFilesToCreate("plan", 1, ["src/new.cs"]);
        snapshots.AddWorkSnapshot("plan", 1, Snapshot("p-1"));
        snapshots.AddWorkSnapshot("plan", 2, Snapshot("p-2"));
        snapshots.AddWorkSnapshot("plan1", 1, Snapshot("q-1"));

        Assert.Equal(["plan:1", "plan:2"], snapshots.WorkSnapshotKeys("plan").Order().ToArray());

        snapshots.RemoveWorkSnapshots("plan");

        Assert.Empty(snapshots.WorkSnapshotKeys("plan"));
        Assert.Null(snapshots.WorkSnapshotAt("plan", 1));
        Assert.Null(snapshots.WorkSnapshotAt("plan", 2));
        Assert.Equal("q-1", snapshots.WorkSnapshotAt("plan1", 1)!.Head);
        Assert.Equal(["src/a.cs"], snapshots.FilesAtStart("plan", 1)!.ToArray());
        Assert.Equal(["src/new.cs"], snapshots.FilesToCreate("plan", 1)!);
    }

    [Fact]
    public void A_removed_work_snapshot_can_be_recorded_again_and_a_missing_step_reads_as_none()
    {
        var snapshots = new StepStartSnapshots();

        Assert.Null(snapshots.FilesAtStart("plan", 1));
        Assert.Null(snapshots.ContentAtStart("plan", 1));
        Assert.Null(snapshots.FilesToCreate("plan", 1)!);
        Assert.Null(snapshots.WorkSnapshotAt("plan", 1));
        Assert.Empty(snapshots.WorkSnapshotKeys("plan"));

        snapshots.AddWorkSnapshot("plan", 1, Snapshot("first"));
        snapshots.RemoveWorkSnapshots("plan");
        snapshots.AddWorkSnapshot("plan", 1, Snapshot("second"));

        Assert.Equal("second", snapshots.WorkSnapshotAt("plan", 1)!.Head);
    }
}
