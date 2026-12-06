using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.AI;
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

    private readonly ScratchFolder _scratch;

    protected ContextTestBase()
    {
        _scratch = new ScratchFolder("fleet-context-tests-", ScratchTeardown.Tolerant);
        Root = _scratch.Path;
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

    /// <summary>Both parts of the context for a call (stable first, then the tail) as one text, or null when there is none; for tests that look at what a call carries as a whole.</summary>
    internal string? Injected(string node)
    {
        ContextInjectionParts parts = Journal.BuildInjectionParts(node);
        string whole = string.Join("\n\n", new[] { parts.Stable, parts.Tail }.Where(p => !string.IsNullOrWhiteSpace(p)));
        return whole.Length == 0 ? null : whole;
    }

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

    /// <summary>
    /// A function invoker over a scratch plan store at <paramref name="plansSubfolder"/> under the test root. Its plan mode
    /// follows <paramref name="planMode"/>, every diagram is accepted, and a check command prints "ok". Internal rather than
    /// protected because the invoker type is internal.
    /// </summary>
    internal FleetFunctionInvoker NewInvoker(HarnessOptions? harness = null, bool planMode = false, int rounds = 25, string plansSubfolder = "plans")
    {
        string configPath = Path.Combine(Path.GetTempPath(), $"fleet-{Guid.NewGuid():N}.json");
        File.WriteAllText(configPath, $$"""
            { "triageModel": "t", "mode": "conservative", "planModeEnabled": {{(planMode ? "true" : "false")}},
              "nodes": [{ "name": "hub", "url": "http://127.0.0.1:11434/v1", "model": "m", "purpose": "", "fallback": true }], "tools": {} }
            """);
        var configStore = TestFleetConfig.Open(configPath);
        string plansDir = Path.Combine(Root, plansSubfolder);
        Directory.CreateDirectory(plansDir);
        var plans = TestPlanStores.Open(plansDir);
        var tools = new PlanTools(plans, TestDoubles.Valid, (_, _, _) => Task.FromResult("ok"));
        return new FleetFunctionInvoker(Journal, NullLogger.Instance, new FleetPlanCallPolicy(new FleetPlanModeService(configStore, RequestContext), plans, new SwappableNameSet(PlanGate.BuiltInReadOnlyTools), tools, rounds), harness: harness);
    }

    /// <summary>
    /// Runs a scripted model through the function-invocation loop, sending every tool call to <paramref name="invoker"/>.
    /// The loop allows 200 model turns and six consecutive tool errors before it stops.
    /// </summary>
    internal static IChatClient FunctionLoop(IChatClient model, FleetFunctionInvoker invoker) =>
        new ChatClientBuilder(model).UseFunctionInvocation(null, o =>
        {
            o.IncludeDetailedErrors = true;
            o.MaximumIterationsPerRequest = 200;
            o.MaximumConsecutiveErrorsPerRequest = 6;
            o.FunctionInvoker = invoker.InvokeAsync;
        }).Build();

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        // A pooled handle on the scratch database is not worth failing a test over, so the folder teardown tolerates IO errors.
        _scratch.Dispose();
    }
}
