using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

/// <summary>
/// A fleet context store, journal and request scope on a scratch folder. Every test class that opens the SQLite-backed
/// record derives from this and shares one xUnit collection, so they run one after another. A test that ends or simulates
/// a restart clears the connection pools, a process-wide call that closes connections another running test is still
/// using: the concurrency test failed about one run in seven with "Cannot access a disposed object: SQLitePCL.sqlite3"
/// while other classes ran beside it.
/// </summary>
[Collection(SqliteRecordCollection)]
public abstract class ContextTestBase : IDisposable
{
    public const string SqliteRecordCollection = "SQLite context record";

    protected ContextTestBase()
    {
        Root = ScratchPaths.Unique("fleet-context-tests-");
        Directory.CreateDirectory(Root);
        Store = OpenStore();
        RequestContext = new FleetRequestContext();
        Journal = new FleetContextJournal(Store, RequestContext, NullLogger.Instance);
    }

    protected string Root { get; }

    internal FleetContextStore Store { get; private set; }

    internal FleetRequestContext RequestContext { get; }

    internal FleetContextJournal Journal { get; private set; }

    protected IConfiguration Configuration =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["FLEET_CONTEXTS_DIR"] = Path.Combine(Root, "contexts"),
                ["FLEET_SESSIONS_DIR"] = Path.Combine(Root, "sessions"),
                ["FLEET_PLANS_DIR"] = Path.Combine(Root, "plans")
            })
            .Build();

    internal FleetContextStore OpenStore() => new(Configuration);

    /// <summary>Simulates the backend being stopped and started again: a brand new store on the same files.</summary>
    internal void Restart()
    {
        SqliteConnection.ClearAllPools();
        Store = OpenStore();
        Journal = new FleetContextJournal(Store, RequestContext, NullLogger.Instance);
    }

    internal static string NewContextId() => Guid.NewGuid().ToString("D");

    internal IDisposable Scope(string contextId, string? taskId = null) =>
        RequestContext.Push(new FleetRequestIdentity(contextId, "run-1", "test", taskId));

    internal static JsonElement Messages(params (string Id, string Role, string Text)[] messages) =>
        JsonSerializer.SerializeToElement(messages.Select(m => new { id = m.Id, role = m.Role, content = m.Text }).ToArray());

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
            // A pooled handle on the scratch database is not worth failing a test over.
        }
    }
}
