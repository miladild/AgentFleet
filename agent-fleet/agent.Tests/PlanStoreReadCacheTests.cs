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

    [Fact]
    public void A_plan_just_saved_is_read_back_without_parsing_and_equals_what_the_file_holds()
    {
        PlanRecord plan = NewPlan("saved");
        PlanRecord updated = _store.Update(plan.Id, current => current with { Title = "saved again" })!;

        PlanRecord? once = _store.Get(plan.Id);
        PlanRecord? twice = _store.Get(plan.Id);
        PlanRecord fromFile = System.Text.Json.JsonSerializer.Deserialize<PlanRecord>(
            File.ReadAllText(Path.Combine(_directory, plan.Id + ".json")),
            new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase })!;

        Assert.Same(once, twice);
        Assert.Equal(updated.Title, once!.Title);
        Assert.Equal(fromFile.Title, once.Title);
        Assert.Equal(fromFile.Steps.Count, once.Steps.Count);
        Assert.Equal(fromFile.UpdatedUtc, once.UpdatedUtc);
    }

    [Fact]
    public void A_file_edited_by_hand_after_a_save_is_seen_by_get()
    {
        PlanRecord plan = NewPlan("by the app");
        _store.Update(plan.Id, current => current with { Goal = "goal" });

        string path = Path.Combine(_directory, plan.Id + ".json");
        File.WriteAllText(path, File.ReadAllText(path).Replace("by the app", "edited by hand!", StringComparison.Ordinal));
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));

        Assert.Equal("edited by hand!", _store.Get(plan.Id)!.Title);
    }

    // Rewrites a saved plan's file as one that is finished and was last changed this many days ago.
    private void Finish(PlanRecord plan, int daysAgo)
    {
        var options = new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase };
        PlanRecord finished = plan with { Status = PlanStatus.Done, UpdatedUtc = DateTimeOffset.UtcNow.AddDays(-daysAgo), ContextId = "c-" + plan.Title };
        string path = Path.Combine(_directory, plan.Id + ".json");
        File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(finished, options));
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
    }

    [Fact]
    public void An_old_finished_plan_is_listed_but_its_record_is_not_kept()
    {
        Finish(NewPlan("old"), daysAgo: 40);

        PlanSummary summary = Assert.Single(_store.List());
        PlanRecord once = Assert.Single(_store.ListRecords());
        PlanRecord twice = Assert.Single(_store.ListRecords());

        Assert.Equal(("old", PlanStatus.Done, 1), (summary.Title, summary.Status, summary.StepsTotal));
        Assert.Equal("old", once.Title);
        Assert.NotSame(once, twice);
        Assert.Equal("old", _store.Get(once.Id)!.Title);
        Assert.True(_store.UsesContext("c-old"));
        Assert.Null(_store.FindActive());
    }

    [Fact]
    public void A_recently_finished_plan_and_an_old_unfinished_one_stay_in_memory()
    {
        Finish(NewPlan("recent"), daysAgo: 1);
        PlanRecord waiting = NewPlan("waiting");

        var first = _store.ListRecords().ToDictionary(plan => plan.Title);
        var second = _store.ListRecords().ToDictionary(plan => plan.Title);

        Assert.Same(first["recent"], second["recent"]);
        Assert.Same(first["waiting"], second["waiting"]);
        Assert.Equal(waiting.Id, _store.FindActive()!.Id);
    }

    [Fact]
    public void The_last_two_old_plans_read_one_at_a_time_are_kept_until_their_file_changes()
    {
        PlanRecord a = NewPlan("a"), b = NewPlan("b"), c = NewPlan("c");
        foreach (PlanRecord plan in new[] { a, b, c }) Finish(plan, daysAgo: 40);

        PlanRecord first = _store.Get(a.Id)!;
        Assert.Same(first, _store.Get(a.Id));

        _store.Get(b.Id);
        _store.Get(c.Id);
        PlanRecord again = _store.Get(a.Id)!;
        Assert.NotSame(first, again);

        string path = Path.Combine(_directory, a.Id + ".json");
        File.WriteAllText(path, File.ReadAllText(path).Replace("\"a\"", "\"edited\"", StringComparison.Ordinal));
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(2));
        Assert.Equal("edited", _store.Get(a.Id)!.Title);
    }

    [Fact]
    public void Old_records_are_read_for_a_list_without_holding_up_other_readers()
    {
        Finish(NewPlan("old"), daysAgo: 40);
        bool othersGotIn = false;
        _store.ReadingOldPlan = _ => othersGotIn = Task.Run(() => _store.List()).Wait(TimeSpan.FromSeconds(10));

        Assert.Equal("old", Assert.Single(_store.ListRecords()).Title);
        Assert.True(othersGotIn);
    }

    [Fact]
    public void A_list_of_records_for_a_window_leaves_out_plans_not_changed_in_it()
    {
        Finish(NewPlan("old"), daysAgo: 40);
        Finish(NewPlan("recent"), daysAgo: 1);

        Assert.Equal("recent", Assert.Single(_store.ListRecords(DateTimeOffset.UtcNow.AddDays(-14))).Title);
        Assert.Equal(2, _store.ListRecords().Count);
    }
}
