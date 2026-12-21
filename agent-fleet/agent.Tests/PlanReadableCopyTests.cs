using Microsoft.Extensions.Configuration;

namespace AgentFleet.Tests;

/// <summary>The readable plan copies follow status and step changes at once, and lag only for run-log events, by a bounded time.</summary>
public sealed class PlanReadableCopyTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "fleet-plan-copies-" + Guid.NewGuid().ToString("N"));
    private readonly FleetPlanStore _store;

    public PlanReadableCopyTests()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["FLEET_PLANS_DIR"] = _directory })
            .Build();
        _store = new FleetPlanStore(configuration) { ReadableCopyInterval = TimeSpan.FromSeconds(30) };
    }

    public void Dispose()
    {
        _store.Dispose();
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    private PlanRecord NewPlan() =>
        _store.Create(new PlanDraft("copies", "g", null, null, null, null, null, null, [new PlanStepInput("step", "do it")]));

    private static PlanRunEvent Note(string text) =>
        new(DateTimeOffset.UtcNow, 1, 1, RunEventKind.AttemptEnded, "standard", "n", text);

    private string Report(PlanRecord plan) => File.ReadAllText(Path.Combine(_directory, plan.Id + ".report.md"));

    [Fact]
    public void A_report_that_cannot_be_written_does_not_throw_from_the_waiting_copy()
    {
        PlanRecord plan = NewPlan();
        _store.AddEvent(plan.Id, Note("first-marker"));
        _store.AddEvent(plan.Id, Note("second-marker"));
        string report = Path.Combine(_directory, plan.Id + ".report.md");
        File.Delete(report);
        Directory.CreateDirectory(report); // writing to a folder is refused with UnauthorizedAccessException

        _store.Dispose();

        Assert.True(Directory.Exists(report));
    }

    [Fact]
    public void A_burst_of_events_writes_the_report_once_and_the_rest_wait()
    {
        PlanRecord plan = NewPlan();
        _store.AddEvent(plan.Id, Note("first-marker"));
        _store.AddEvent(plan.Id, Note("second-marker"));

        string report = Report(plan);
        Assert.Contains("first-marker", report, StringComparison.Ordinal);
        Assert.DoesNotContain("second-marker", report, StringComparison.Ordinal);
    }

    [Fact]
    public void Waiting_events_reach_the_report_when_the_host_stops()
    {
        PlanRecord plan = NewPlan();
        _store.AddEvent(plan.Id, Note("first-marker"));
        _store.AddEvent(plan.Id, Note("second-marker"));

        _store.Dispose();

        Assert.Contains("second-marker", Report(plan), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Waiting_events_reach_the_report_when_the_interval_is_up()
    {
        _store.ReadableCopyInterval = TimeSpan.FromMilliseconds(150);
        PlanRecord plan = NewPlan();
        _store.AddEvent(plan.Id, Note("first-marker"));
        _store.AddEvent(plan.Id, Note("second-marker"));

        for (int attempt = 0; attempt < 50 && !Report(plan).Contains("second-marker", StringComparison.Ordinal); attempt++)
        {
            await Task.Delay(100);
        }

        Assert.Contains("second-marker", Report(plan), StringComparison.Ordinal);
    }

    [Fact]
    public void A_status_change_writes_the_page_at_once()
    {
        PlanRecord plan = NewPlan();
        _store.AddEvent(plan.Id, Note("first-marker"));

        _store.Update(plan.Id, current => current with { Title = "renamed copies" });

        Assert.Contains("renamed copies", File.ReadAllText(Path.Combine(_directory, plan.Id + ".md")), StringComparison.Ordinal);
    }
}
