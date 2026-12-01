using Microsoft.Data.Sqlite;

namespace AgentFleet.Tests;

public sealed class FleetContextStoreRecoveryTests : ContextTestBase
{
    [Fact]
    public void A_damaged_database_is_set_aside_and_the_backend_still_starts_with_a_fresh_one()
    {
        string id = NewContextId();
        Store.UpsertMessages(id, "Before the damage", Messages(("m", "user", "hello")));
        SqliteConnection.ClearAllPools();
        string database = Store.DatabasePath;
        File.WriteAllText(database, "this is not a database, something overwrote it");
        File.Delete(database + "-wal");
        File.Delete(database + "-shm");

        FleetContextStore reopened = OpenStore();

        Assert.NotNull(reopened.RecoveredFrom);
        Assert.True(File.Exists(reopened.RecoveredFrom));
        Assert.Contains("something overwrote it", File.ReadAllText(reopened.RecoveredFrom!));
        Assert.Empty(reopened.ListContexts());
        reopened.UpsertMessages(id, "After", Messages(("m", "user", "still works")));
        Assert.Equal("After", reopened.GetContext(id)!.Title);
    }

    [Fact]
    public void A_healthy_database_is_never_moved()
    {
        Store.EnsureContext(NewContextId(), "fine");
        Restart();

        Assert.Null(Store.RecoveredFrom);
        Assert.Single(Store.ListContexts());
    }
}
