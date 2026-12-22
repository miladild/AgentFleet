using Microsoft.Data.Sqlite;

namespace AgentFleet.Tests;

/// <summary>
/// Lets go of the SQLite connections a context store leaves in the connection pool. The store is not disposable and gives each
/// connection back to the pool when a call ends, and a pooled connection keeps the database file open. Windows refuses to delete
/// a folder that holds an open file, so a test that opens a store must release it before its scratch folder is removed.
/// </summary>
internal static class ContextDatabasePool
{
    /// <summary>
    /// Closes the pooled connections to every database file under <paramref name="root"/>. Each database file has a pool of its own,
    /// so only the connections to these files are closed. A process-wide <c>SqliteConnection.ClearAllPools()</c> would also close
    /// connections that tests running beside this one still use.
    /// </summary>
    /// <param name="root">The folder that holds the context database, or a folder above it.</param>
    public static void Release(string root)
    {
        if (!Directory.Exists(root)) return;
        foreach (string database in Directory.EnumerateFiles(root, "*.db", SearchOption.AllDirectories))
        {
            // A pool is found by its connection string, so the string is built the way ContextDatabase builds the one it opens
            // its connections with. If the two ever differ, no pool is found and the folder delete that follows says so.
            string connectionString = new SqliteConnectionStringBuilder
            {
                DataSource = database,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Pooling = true
            }.ToString();
            using var connection = new SqliteConnection(connectionString);
            SqliteConnection.ClearPool(connection);
        }
    }
}
