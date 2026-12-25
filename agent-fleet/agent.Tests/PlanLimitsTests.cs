using System.Text.Json;
using Microsoft.Extensions.Configuration;

namespace AgentFleet.Tests;

/// <summary>
/// The plan-run limits: the config file's limits block wins over the environment, which wins over the built-in default; the
/// ranges are checked when the config is saved; a machine's own attempt time wins over the fleet-wide one; and the limits and
/// the machine setting survive a save and a reopen.
/// </summary>
public sealed class PlanLimitsTests : IDisposable
{
    private readonly ScratchFolder _dir = new("plan-limits-tests-");

    private string ConfigPath => Path.Combine(_dir, "fleet.config.json");

    public void Dispose() => _dir.Dispose();

    private FleetConfigStore Open() =>
        new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["FLEET_CONFIG_PATH"] = ConfigPath }).Build());

    private static FleetSettings Environment(Dictionary<string, string?> values) =>
        FleetSettings.FromConfiguration(new ConfigurationBuilder().AddInMemoryCollection(values).Build());

    [Fact]
    public void With_nothing_set_every_limit_is_its_built_in_default()
    {
        PlanLimits limits = PlanLimits.Resolve(null, Environment([]));

        Assert.Equal(new PlanLimit(30, PlanLimitSource.Default), limits.AttemptMinutes);
        Assert.Equal(new PlanLimit(240, PlanLimitSource.Default), limits.StepMinutes);
        Assert.Equal(new PlanLimit(8, PlanLimitSource.Default), limits.RunHours);
        Assert.Equal(new PlanLimit(25, PlanLimitSource.Default), limits.ToolCallsPerRound);
        Assert.Equal(new PlanLimit(3, PlanLimitSource.Default), limits.RoundsPerStage);
        Assert.Equal(new PlanLimit(3, PlanLimitSource.Default), limits.AttemptsPerStep);
        Assert.Equal(new PlanLimit(10, PlanLimitSource.Default), limits.ModelWaitMinutes);
        Assert.Equal(TimeSpan.FromHours(8), limits.RunDuration);
    }

    [Fact]
    public void The_config_wins_over_the_environment_which_wins_over_the_default()
    {
        FleetSettings environment = Environment(new()
        {
            ["FLEET_PLAN_ATTEMPT_MINUTES"] = "45",
            ["FLEET_PLAN_STEP_MINUTES"] = "120",
            ["FLEET_PLAN_STEP_TOOL_ROUNDS"] = "not a number",
        });
        var config = new FleetLimitsConfig(AttemptMinutes: 60, RunHours: 12, AttemptsPerStep: 5);

        PlanLimits limits = PlanLimits.Resolve(config, environment);

        Assert.Equal(new PlanLimit(60, PlanLimitSource.Fleet), limits.AttemptMinutes);
        Assert.Equal(new PlanLimit(120, PlanLimitSource.Environment), limits.StepMinutes);
        Assert.Equal(new PlanLimit(12, PlanLimitSource.Fleet), limits.RunHours);
        Assert.Equal(new PlanLimit(25, PlanLimitSource.Default), limits.ToolCallsPerRound);
        Assert.Equal(new PlanLimit(3, PlanLimitSource.Default), limits.RoundsPerStage);
        Assert.Equal(new PlanLimit(5, PlanLimitSource.Fleet), limits.AttemptsPerStep);
    }

    [Fact]
    public void An_environment_value_equal_to_the_default_is_still_named_as_the_environment()
    {
        PlanLimits limits = PlanLimits.Resolve(new FleetLimitsConfig(), Environment(new() { ["FLEET_PLAN_ROUNDS_PER_RUNG"] = "3" }));

        Assert.Equal(new PlanLimit(3, PlanLimitSource.Environment), limits.RoundsPerStage);
    }

    [Fact]
    public void A_machine_attempt_time_wins_over_the_fleet_wide_one()
    {
        PlanLimits limits = PlanLimits.Resolve(new FleetLimitsConfig(AttemptMinutes: 40), FleetSettings.Defaults);

        Assert.Equal(new PlanLimit(90, PlanLimitSource.Machine), limits.AttemptLimitFor(90));
        Assert.Equal(new PlanLimit(40, PlanLimitSource.Fleet), limits.AttemptLimitFor(null));
    }

    [Fact]
    public void The_description_names_every_limit_with_its_source()
    {
        PlanLimits limits = PlanLimits.Resolve(new FleetLimitsConfig(StepMinutes: 90), FleetSettings.Defaults);

        Assert.Equal(
            "attemptMinutes=30 (default), stepMinutes=90 (fleet), runHours=8 (default), toolCallsPerRound=25 (default), roundsPerStage=3 (default), attemptsPerStep=3 (default), modelWaitMinutes=10 (default)",
            limits.Describe());
    }

    [Theory]
    [InlineData("""{ "attemptMinutes": 4 }""", "limits.attemptMinutes is 4: use 5 to 240 minutes")]
    [InlineData("""{ "attemptMinutes": 241 }""", "limits.attemptMinutes is 241: use 5 to 240 minutes")]
    [InlineData("""{ "stepMinutes": 1441 }""", "limits.stepMinutes is 1441: use 5 to 1440 minutes")]
    [InlineData("""{ "runHours": 0 }""", "limits.runHours is 0: use 1 to 48 hours")]
    [InlineData("""{ "runHours": 49 }""", "limits.runHours is 49: use 1 to 48 hours")]
    [InlineData("""{ "toolCallsPerRound": 201 }""", "limits.toolCallsPerRound is 201: use 5 to 200 tool-call rounds")]
    [InlineData("""{ "roundsPerStage": 0 }""", "limits.roundsPerStage is 0: use 1 to 10 rounds")]
    [InlineData("""{ "attemptsPerStep": 0 }""", "limits.attemptsPerStep is 0: use 1 to 10 attempts")]
    [InlineData("""{ "attemptsPerStep": 11 }""", "limits.attemptsPerStep is 11: use 1 to 10 attempts")]
    [InlineData("""{ "modelWaitMinutes": 0 }""", "limits.modelWaitMinutes is 0: use 1 to 1440 minutes")]
    public void A_limit_out_of_range_is_refused_with_its_range(string limitsJson, string expected)
    {
        FleetConfigStore store = Open();
        FleetLimitsConfig limits = JsonSerializer.Deserialize<FleetLimitsConfig>(limitsJson, JsonSerializerOptions.Web)!;

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() => store.Save(store.Current with { Limits = limits }));

        Assert.StartsWith(expected, exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(241)]
    public void A_machine_attempt_time_out_of_range_is_refused(int minutes)
    {
        FleetConfigStore store = Open();
        FleetConfig current = store.Current;
        FleetNodeConfig first = current.Nodes[0] with { AttemptMinutes = minutes };

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() =>
            store.Save(current with { Nodes = [first, .. current.Nodes.Skip(1)] }));

        Assert.Equal(
            $"Node '{first.Name}' has attemptMinutes {minutes}: use 5 to 240 minutes, or leave it out for the fleet-wide limit.",
            exception.Message);
    }

    [Fact]
    public void Limits_at_the_ends_of_their_ranges_are_accepted()
    {
        FleetConfigStore store = Open();

        store.Save(store.Current with { Limits = new FleetLimitsConfig(5, 1440, 48, 200, 1, 10) });
        store.Save(store.Current with { Limits = new FleetLimitsConfig(240, 5, 1, 5, 10, 1) });

        Assert.Equal(new FleetLimitsConfig(240, 5, 1, 5, 10, 1), Open().Current.Limits);
    }

    [Fact]
    public void The_limits_and_a_machine_attempt_time_survive_a_save_and_a_reopen()
    {
        FleetConfigStore store = Open();
        FleetConfig current = store.Current;
        FleetNodeConfig first = current.Nodes[0] with { AttemptMinutes = 75 };
        var limits = new FleetLimitsConfig(AttemptMinutes: 45, RunHours: 10);

        store.Save(current with { Nodes = [first, .. current.Nodes.Skip(1)], Limits = limits });
        FleetConfig reopened = Open().Current;

        Assert.Equal(limits, reopened.Limits);
        Assert.Equal(75, reopened.Nodes[0].AttemptMinutes);
        Assert.All(reopened.Nodes.Skip(1), node => Assert.Null(node.AttemptMinutes));
        using JsonDocument file = JsonDocument.Parse(File.ReadAllText(ConfigPath));
        Assert.Equal(45, file.RootElement.GetProperty("limits").GetProperty("attemptMinutes").GetInt32());
        Assert.Equal(75, file.RootElement.GetProperty("nodes")[0].GetProperty("attemptMinutes").GetInt32());
    }

    [Fact]
    public void A_node_update_sets_and_clears_the_machine_attempt_time_as_sent()
    {
        var previous = new FleetNodeConfig("worker-a", "http://worker.example.test/v1", "m", "w", FleetTiers.Standard, AttemptMinutes: 60);
        var withTime = new FleetConfigNodeUpdate("worker-a", "http://worker.example.test/v1", "m", "w", FleetTiers.Standard, AttemptMinutes: 90);
        var without = new FleetConfigNodeUpdate("worker-a", "http://worker.example.test/v1", "m", "w", FleetTiers.Standard);

        Assert.Equal(90, FleetConfigStore.MergeNode(withTime, previous).AttemptMinutes);
        Assert.Null(FleetConfigStore.MergeNode(without, previous).AttemptMinutes);
    }

    [Fact]
    public void The_config_response_shows_the_saved_limits_those_in_effect_and_the_ranges()
    {
        FleetConfig config = Open().Current with { Limits = new FleetLimitsConfig(AttemptMinutes: 50) };
        FleetSettings environment = Environment(new() { ["FLEET_PLAN_STEP_MINUTES"] = "100" });

        ConfigEndpoints.LimitsPayload payload = ConfigEndpoints.LimitsPayloadOf(config, environment);
        using JsonDocument json = JsonDocument.Parse(JsonSerializer.Serialize(new { payload.Limits, payload.InEffect, payload.Ranges }, JsonSerializerOptions.Web));
        JsonElement root = json.RootElement;

        Assert.Equal(50, root.GetProperty("limits").GetProperty("attemptMinutes").GetInt32());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("limits").GetProperty("stepMinutes").ValueKind);
        Assert.Equal(7, root.GetProperty("limits").EnumerateObject().Count());
        Assert.Equal("fleet", root.GetProperty("inEffect").GetProperty("attemptMinutes").GetProperty("source").GetString());
        Assert.Equal(100, root.GetProperty("inEffect").GetProperty("stepMinutes").GetProperty("value").GetInt32());
        Assert.Equal("environment", root.GetProperty("inEffect").GetProperty("stepMinutes").GetProperty("source").GetString());
        JsonElement runHours = root.GetProperty("ranges").GetProperty("runHours");
        Assert.Equal(1, runHours.GetProperty("min").GetInt32());
        Assert.Equal(48, runHours.GetProperty("max").GetInt32());
        Assert.Equal(8, runHours.GetProperty("default").GetInt32());
        Assert.Equal(JsonValueKind.Null, runHours.GetProperty("environmentKey").ValueKind);
        JsonElement attemptFallback = root.GetProperty("ranges").GetProperty("attemptMinutes").GetProperty("fallback");
        Assert.Equal(30, attemptFallback.GetProperty("value").GetInt32());
        Assert.Equal("default", attemptFallback.GetProperty("source").GetString());
    }

    [Fact]
    public void A_run_reads_the_limits_again_when_it_starts_and_a_machine_its_own_attempt_time()
    {
        PlanLimits limits = PlanLimits.Resolve(new FleetLimitsConfig(AttemptMinutes: 20, StepMinutes: 60, AttemptsPerStep: 2), FleetSettings.Defaults);
        int? workerMinutes = null;
        var runLimits = new RunLimits(new PlanRunnerOptions(), new PlanRunnerServices
        {
            Limits = () => limits,
            MachineAttemptMinutes = machine => machine == "worker-a" ? workerMinutes : null
        });

        Assert.Equal(new AttemptTimeLimit(TimeSpan.FromMinutes(20), PlanLimitSource.Fleet), runLimits.AttemptLimitFor("worker-a"));
        Assert.Equal(TimeSpan.FromMinutes(60), runLimits.StepClock);
        Assert.Equal(2, runLimits.AttemptsPerStep);

        // A machine setting is read when the attempt starts; a fleet-wide change only when the next run starts.
        workerMinutes = 100;
        limits = PlanLimits.Resolve(new FleetLimitsConfig(AttemptMinutes: 25, AttemptsPerStep: 4), FleetSettings.Defaults);
        Assert.Equal(new AttemptTimeLimit(TimeSpan.FromMinutes(100), PlanLimitSource.Machine), runLimits.AttemptLimitFor("worker-a"));
        Assert.Equal(new AttemptTimeLimit(TimeSpan.FromMinutes(20), PlanLimitSource.Fleet), runLimits.AttemptLimitFor("hub"));
        Assert.Equal(2, runLimits.AttemptsPerStep);

        runLimits.ReadForRun();

        Assert.Equal(new AttemptTimeLimit(TimeSpan.FromMinutes(25), PlanLimitSource.Fleet), runLimits.AttemptLimitFor("hub"));
        Assert.Equal(4, runLimits.AttemptsPerStep);
        Assert.Equal(TimeSpan.FromMinutes(240), runLimits.StepClock);
    }

    [Fact]
    public void Without_a_limits_source_a_runner_keeps_its_own_options_exactly()
    {
        var runLimits = new RunLimits(
            new PlanRunnerOptions { AttemptTimeout = TimeSpan.FromSeconds(2), StepClock = TimeSpan.FromMinutes(7), AttemptsPerStep = 1 },
            new PlanRunnerServices());

        Assert.Equal(TimeSpan.FromSeconds(2), runLimits.AttemptLimitFor("worker-a").Duration);
        Assert.Equal(TimeSpan.FromMinutes(7), runLimits.StepClock);
        Assert.Equal(1, runLimits.AttemptsPerStep);
        Assert.Equal("Attempt time limit: 2 seconds (fleet).", runLimits.AttemptLimitFor(null).Describe());
    }
}
