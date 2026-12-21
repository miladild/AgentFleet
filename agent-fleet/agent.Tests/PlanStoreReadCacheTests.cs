using Microsoft.Extensions.Configuration;

namespace AgentFleet.Tests;

/// <summary>The plan list keeps each parsed plan until its file changes, and still sees every change, saved or made by hand.</summary>
public sealed class PlanStoreReadCacheTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "fleet-plan-cache-" + Guid.NewGuid().ToString("N"));
    private readonly FleetPlanStore _store;

    public PlanStoreReadCacheTests()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["FLEET_PLANS_DIR"] = _directory })
            .Build();
        _store = new FleetPlanStore(configuration);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    private PlanRecord NewPlan(string title) =>
        _store.Create(new PlanDraft(title, "g", null, null, null, null, null, null, [new PlanStepInput("step", "do it")]));

    [Fact]
    public void An_unchanged_plan_comes_back_as_the_same_record_without_being_read_again()
    {
        PlanRecord plan = NewPlan("first");

        PlanRecord once = Assert.Single(_store.ListRecords());
        PlanRecord twice = Assert.Single(_store.ListRecords());

        Assert.Equal(plan.Id, once.Id);
        Assert.Same(once, twice);
    }

    [Fact]
    public void A_saved_change_is_seen_by_the_next_list()
    {
        PlanRecord plan = NewPlan("before");
        Assert.Equal("before", Assert.Single(_store.List()).Title);

        _store.Update(plan.Id, current => current with { Title = "after" });

        Assert.Equal("after", Assert.Single(_store.List()).Title);
        Assert.Equal("after", Assert.Single(_store.ListRecords()).Title);
    }

    [Fact]
    public void A_file_changed_outside_the_app_is_read_again()
    {
        PlanRecord plan = NewPlan("by the app");
        Assert.Single(_store.List());

        string path = Path.Combine(_directory, plan.Id + ".json");
        File.WriteAllText(path, File.ReadAllText(path).Replace("by the app", "edited by hand", StringComparison.Ordinal));
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));

        Assert.Equal("edited by hand", Assert.Single(_store.List()).Title);
    }

    [Fact]
    public void A_deleted_or_broken_file_drops_out_of_the_list()
    {
        PlanRecord kept = NewPlan("kept");
        PlanRecord deleted = NewPlan("deleted");
        PlanRecord broken = NewPlan("broken");
        Assert.Equal(3, _store.List().Count);

        File.Delete(Path.Combine(_directory, deleted.Id + ".json"));
        File.WriteAllText(Path.Combine(_directory, broken.Id + ".json"), "{ not json");

        Assert.Equal(kept.Id, Assert.Single(_store.List()).Id);
    }
}
