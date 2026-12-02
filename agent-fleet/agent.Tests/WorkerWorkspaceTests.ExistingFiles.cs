namespace AgentFleet.Tests;

public sealed partial class WorkerWorkspaceTests
{
    // worker's copy, the hub's copy (null: the hub no longer has the file), what the worker held at the last sync (null: none recorded)
    [Theory]
    [InlineData("w", "w", null, "Matches")]
    [InlineData("w", "w", "older", "Matches")]
    // The runner rolled a round back: the hub holds the older content, the worker is as it was synced.
    [InlineData("worse", "better", "worse", "Replace")]
    // The worker's file was changed after the last sync: that is unsynced work, whatever the hub holds.
    [InlineData("edited", "better", "worse", "Refuse")]
    // Nothing is known of the worker's copy (a restart): refuse, as before.
    [InlineData("worse", "better", null, "Refuse")]
    // The file is gone from the hub (a rollback to before it existed): removed only when it is as it was synced.
    [InlineData("worse", null, "worse", "Remove")]
    [InlineData("edited", null, "worse", "Refuse")]
    [InlineData("worse", null, null, "Refuse")]
    public void An_existing_worker_file_is_replaced_only_when_nobody_touched_it_since_the_last_sync(
        string worker, string? hub, string? lastSynced, string expected)
    {
        Assert.Equal(expected, WorkerWorkspaceSession.JudgeExistingWorkerFile(worker, hub, lastSynced).ToString());
    }

    [Theory]
    // A frozen file that differs from the hub copy is put back from it, even with no sync record: nothing unsynced can be lost.
    [InlineData("edited", "better", null, "Replace")]
    [InlineData("edited", "better", "worse", "Replace")]
    // A frozen file that already matches the hub copy is left as it is.
    [InlineData("better", "better", null, "Matches")]
    // A frozen file the hub no longer has is not replaced: refuse, as before.
    [InlineData("edited", null, null, "Refuse")]
    [InlineData("edited", null, "worse", "Refuse")]
    public void A_frozen_worker_file_that_differs_from_the_hub_copy_is_replaced_by_it(
        string worker, string? hub, string? lastSynced, string expected)
    {
        Assert.Equal(expected, WorkerWorkspaceSession.JudgeExistingWorkerFile(worker, hub, lastSynced, frozen: true).ToString());
    }

    [Theory]
    // The same inputs for a file that is not frozen keep the old answer: unknown unsynced work is refused.
    [InlineData("edited", "better", null, "Refuse")]
    [InlineData("edited", "better", "worse", "Refuse")]
    public void The_same_file_that_is_not_frozen_is_still_refused_when_it_differs_from_the_hub_copy(
        string worker, string? hub, string? lastSynced, string expected)
    {
        Assert.Equal(expected, WorkerWorkspaceSession.JudgeExistingWorkerFile(worker, hub, lastSynced, frozen: false).ToString());
    }
}
