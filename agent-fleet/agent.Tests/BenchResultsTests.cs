using System.Globalization;
using System.Text.Json;

namespace AgentFleet.Tests;

// Importing bench results: the shared fixtures and the reading and duplicate rules. The other parts cover grouping
// (BenchResultsTests.Grouping.cs), judging (BenchResultsTests.Judging.cs), input limits (BenchResultsTests.Limits.cs)
// and the stored file (BenchResultsTests.Storage.cs).
public sealed partial class BenchResultsTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 10, 14, 12, 0, 0, TimeSpan.Zero);
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private readonly string _directory = ScratchPaths.Unique("fleet-bench-results-");

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); }
        catch (IOException) { }
    }

    private BenchResultStore Store() => new(Path.Combine(_directory, "lab"));

    private string StoreFile => Path.Combine(_directory, "lab", "bench-results.jsonl");

    private static string Plan(int number) => number.ToString("x32", CultureInfo.InvariantCulture);

    // One line, as a batch writes it: the same fields, including the times that the import does not keep.
    private static string Line(int number, string task, string status, bool hiddenPass, string models = "example-node-a",
        int parked = 0, bool timedOut = false, string error = "") => JsonSerializer.Serialize(new
    {
        planId = Plan(number),
        task,
        run = 1,
        status,
        hiddenPass,
        falseAccept = status == "done" && !hiddenPass,
        completed = status == "done" && hiddenPass,
        timedOut,
        minutes = 5.5,
        stepsDone = 3,
        stepsParked = parked,
        rounds = 9,
        maxRung = 1.0,
        parkCauses = parked > 0 ? "no-progress" : string.Empty,
        models,
        blockedReason = string.Empty,
        error,
    });

    private static string Lines(params string[] lines) => string.Join("\n", lines);

    // A run record as the batch writes it: the machines and their models, and when the batch started.
    private static string Run(params (string Name, string Model)[] nodes) => RunStartedAt(Now.AddDays(-1), nodes);

    private static string RunStartedAt(DateTimeOffset startedAtUtc, params (string Name, string Model)[] nodes) => JsonSerializer.Serialize(new
    {
        startedAtUtc = startedAtUtc.ToString("o", CultureInfo.InvariantCulture),
        options = new { tier = "standard", repeat = 3, workerOnly = true, review = "auto", autoRetries = (int?)null, timeoutMinutes = 120, tasks = new[] { "slugify" } },
        nodes = nodes.Select(node => new { name = node.Name, model = node.Model }),
    });

    private static MemoryStream Body(string resultsJsonl, string? run, Dictionary<string, string?>? models, string? label)
    {
        var envelope = new Dictionary<string, object?> { ["resultsJsonl"] = resultsJsonl };
        if (run is not null) envelope["run"] = run;
        if (models is not null) envelope["models"] = models;
        if (label is not null) envelope["label"] = label;
        return new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(envelope));
    }

    private static Task<BenchImportResult> Import(BenchResultStore store, string resultsJsonl, string? run = null,
        Dictionary<string, string?>? models = null, string? label = null, DateTimeOffset? nowUtc = null) =>
        store.ImportAsync(Body(resultsJsonl, run, models, label), nowUtc ?? Now, CancellationToken.None);

    private static BenchModelGroup Group(BenchModelsResult result, string node, string model) =>
        result.Groups.Single(group => group.Node == node && group.Model == model);

    [Fact]
    public async Task Lines_that_cannot_be_read_are_skipped_and_counted_and_blank_lines_are_ignored()
    {
        string text = Lines(
            Line(1, "slugify", "done", true),
            "{ not json",
            "[1, 2, 3]",
            "{\"task\":\"slugify\",\"status\":\"done\"}",
            string.Empty,
            Line(2, "slugify", "blocked", false));

        BenchImportResult result = await Import(Store(), text, Run(("example-node-a", "model-alpha")));

        Assert.Equal(2, result.Imported);
        Assert.Equal(0, result.Duplicates);
        Assert.Equal(3, result.Skipped);
        Assert.Equal(["model-alpha"], result.Models);
    }

    [Fact]
    public async Task Unknown_and_old_fields_are_ignored_and_missing_fields_take_safe_defaults()
    {
        // An older line: no hidden-test flag, a field the import never keeps, and one it does not know at all.
        string older = "{\"planId\":\"" + Plan(7) + "\",\"task\":\"slugify\",\"status\":\"done\",\"models\":\"example-node-a\"," +
            "\"minutes\":12.5,\"tokensPerSecond\":30,\"futureField\":{\"x\":1}}";
        BenchResultStore store = Store();

        await Import(store, older, Run(("example-node-a", "model-alpha")));

        BenchModelGroup group = Group(store.Models(null, Now), "example-node-a", "model-alpha");
        Assert.Equal(1, group.Runs);
        Assert.Equal(0, group.DoneAndCorrect);
        Assert.Equal(1, group.FalseAccepts);
        Assert.Equal(0, group.Errors);
    }

    [Fact]
    public async Task Importing_the_same_file_twice_adds_nothing()
    {
        BenchResultStore store = Store();
        string text = Lines(Line(1, "slugify", "done", true), Line(2, "slugify", "blocked", false));
        string run = Run(("example-node-a", "model-alpha"));
        await Import(store, text, run);

        BenchImportResult again = await Import(store, text, run);

        Assert.Equal(0, again.Imported);
        Assert.Equal(2, again.Duplicates);
        Assert.Equal(0, again.Skipped);
        BenchModelsResult result = store.Models(null, Now);
        Assert.Equal(2, Group(result, "example-node-a", "model-alpha").Runs);
        Assert.Single(result.Imports);
    }

    [Fact]
    public async Task A_plan_repeated_inside_one_file_is_counted_once()
    {
        string line = Line(1, "slugify", "done", true);

        BenchImportResult result = await Import(Store(), Lines(line, line), Run(("example-node-a", "model-alpha")));

        Assert.Equal(1, result.Imported);
        Assert.Equal(1, result.Duplicates);
    }

    [Fact]
    public async Task A_byte_order_mark_at_the_start_of_a_later_line_does_not_hide_that_line()
    {
        // Two results files joined by hand: the second one still starts with the mark its writer put at the top of the file.
        string text = Line(1, "slugify", "done", true) + "\n" + (char)0xFEFF + Line(2, "slugify", "done", true);

        BenchImportResult result = await Import(Store(), text, Run(("example-node-a", "model-alpha")));

        Assert.Equal(2, result.Imported);
        Assert.Equal(0, result.Skipped);
    }
}
