using Microsoft.Extensions.Configuration;

namespace AgentFleet.Tests;

/// <summary>
/// The four plan-run limits read at startup. Each expected value is what the original inline startup code produced:
/// a value is used only when int.TryParse accepts it and it lies within the range; anything else gives the default.
/// Keys, ranges and defaults:
///   FLEET_PLAN_STEP_TOOL_ROUNDS   int, 5 to 200,  default 25
///   FLEET_PLAN_STEP_MINUTES       int, 5 to 1440, default 240 (the 4 hour step clock)
///   FLEET_PLAN_ATTEMPT_MINUTES    int, 5 to 240,  default 30 (the attempt timeout)
///   FLEET_PLAN_ROUNDS_PER_RUNG    int, 1 to 10,   default 3 (the repair ladder's rounds per rung)
/// </summary>
public sealed class FleetSettingsTests
{
    private const string Rounds = "FLEET_PLAN_STEP_TOOL_ROUNDS";
    private const string StepMinutes = "FLEET_PLAN_STEP_MINUTES";
    private const string AttemptMinutes = "FLEET_PLAN_ATTEMPT_MINUTES";
    private const string RoundsPerRung = "FLEET_PLAN_ROUNDS_PER_RUNG";

    [Fact]
    public void With_no_configuration_the_defaults_are_25_240_30_and_3()
    {
        FleetSettings settings = FleetSettings.FromConfiguration(Config(new Dictionary<string, string?>()));

        Assert.Equal(25, settings.PlanStepToolRounds);
        Assert.Equal(240, settings.PlanStepMinutes);
        Assert.Equal(30, settings.PlanAttemptMinutes);
        Assert.Equal(3, settings.PlanRoundsPerRung);
    }

    [Theory]
    // Rounds: 5 to 200
    [InlineData(Rounds, "5", 5)]
    [InlineData(Rounds, "200", 200)]
    [InlineData(Rounds, "199", 199)]
    [InlineData(Rounds, "25", 25)]
    [InlineData(Rounds, " 10 ", 10)]
    [InlineData(Rounds, "\t12\t", 12)]
    [InlineData(Rounds, "+10", 10)]
    [InlineData(Rounds, "007", 7)]
    // Step minutes: 5 to 1440
    [InlineData(StepMinutes, "5", 5)]
    [InlineData(StepMinutes, "1440", 1440)]
    [InlineData(StepMinutes, "60", 60)]
    [InlineData(StepMinutes, " 90 ", 90)]
    // Attempt minutes: 5 to 240
    [InlineData(AttemptMinutes, "5", 5)]
    [InlineData(AttemptMinutes, "240", 240)]
    [InlineData(AttemptMinutes, "30", 30)]
    // Rounds per rung: 1 to 10
    [InlineData(RoundsPerRung, "1", 1)]
    [InlineData(RoundsPerRung, "10", 10)]
    [InlineData(RoundsPerRung, " 2 ", 2)]
    [InlineData(RoundsPerRung, "+4", 4)]
    public void Values_inside_the_range_are_used_as_given(string key, string value, int expected)
    {
        Assert.Equal(expected, Read(key, value));
    }

    [Theory]
    // Missing, blank and not-a-number values give the default
    [InlineData(Rounds, null, 25)]
    [InlineData(Rounds, "", 25)]
    [InlineData(Rounds, "   ", 25)]
    [InlineData(Rounds, "abc", 25)]
    [InlineData(Rounds, "12.5", 25)]
    [InlineData(Rounds, "1e2", 25)]
    [InlineData(Rounds, "1,000", 25)]
    [InlineData(Rounds, "0x10", 25)]
    [InlineData(Rounds, "10abc", 25)]
    // Outside the range, below zero, or too large for an int give the default
    [InlineData(Rounds, "4", 25)]
    [InlineData(Rounds, "0", 25)]
    [InlineData(Rounds, "201", 25)]
    [InlineData(Rounds, "-5", 25)]
    [InlineData(Rounds, "99999999999999999999", 25)]
    [InlineData(StepMinutes, null, 240)]
    [InlineData(StepMinutes, "", 240)]
    [InlineData(StepMinutes, "abc", 240)]
    [InlineData(StepMinutes, "4", 240)]
    [InlineData(StepMinutes, "0", 240)]
    [InlineData(StepMinutes, "1441", 240)]
    [InlineData(StepMinutes, "-1", 240)]
    [InlineData(StepMinutes, "99999999999999999999", 240)]
    [InlineData(AttemptMinutes, null, 30)]
    [InlineData(AttemptMinutes, "", 30)]
    [InlineData(AttemptMinutes, "abc", 30)]
    [InlineData(AttemptMinutes, "4", 30)]
    [InlineData(AttemptMinutes, "241", 30)]
    [InlineData(AttemptMinutes, "-30", 30)]
    [InlineData(AttemptMinutes, "99999999999999999999", 30)]
    [InlineData(RoundsPerRung, null, 3)]
    [InlineData(RoundsPerRung, "", 3)]
    [InlineData(RoundsPerRung, "abc", 3)]
    [InlineData(RoundsPerRung, "0", 3)]
    [InlineData(RoundsPerRung, "11", 3)]
    [InlineData(RoundsPerRung, "-1", 3)]
    [InlineData(RoundsPerRung, "99999999999999999999", 3)]
    public void Missing_invalid_or_out_of_range_values_give_the_default(string key, string? value, int expected)
    {
        Assert.Equal(expected, Read(key, value));
    }

    [Fact]
    public void Each_key_is_read_exactly_once_and_only_these_four_are_read()
    {
        var configuration = new CountingConfiguration(new Dictionary<string, string?>
        {
            [Rounds] = "50",
            [StepMinutes] = "120",
            [AttemptMinutes] = "45",
            [RoundsPerRung] = "4",
        });

        FleetSettings settings = FleetSettings.FromConfiguration(configuration);

        Assert.Equal(50, settings.PlanStepToolRounds);
        Assert.Equal(120, settings.PlanStepMinutes);
        Assert.Equal(45, settings.PlanAttemptMinutes);
        Assert.Equal(4, settings.PlanRoundsPerRung);
        Assert.Equal(4, configuration.Reads.Count);
        Assert.All(configuration.Reads, pair => Assert.Equal(1, pair.Value));
    }

    [Fact]
    public void A_bad_value_for_one_key_does_not_change_the_others()
    {
        FleetSettings settings = FleetSettings.FromConfiguration(Config(new Dictionary<string, string?>
        {
            [Rounds] = "nope",
            [StepMinutes] = "600",
            [AttemptMinutes] = "-1",
            [RoundsPerRung] = "7",
        }));

        Assert.Equal(25, settings.PlanStepToolRounds);
        Assert.Equal(600, settings.PlanStepMinutes);
        Assert.Equal(30, settings.PlanAttemptMinutes);
        Assert.Equal(7, settings.PlanRoundsPerRung);
    }

    private static int Read(string key, string? value)
    {
        FleetSettings settings = FleetSettings.FromConfiguration(Config(new Dictionary<string, string?> { [key] = value }));
        return key switch
        {
            Rounds => settings.PlanStepToolRounds,
            StepMinutes => settings.PlanStepMinutes,
            AttemptMinutes => settings.PlanAttemptMinutes,
            RoundsPerRung => settings.PlanRoundsPerRung,
            _ => throw new ArgumentOutOfRangeException(nameof(key), key, "Not one of the four plan-run keys."),
        };
    }

    private static IConfiguration Config(Dictionary<string, string?> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    /// <summary>Counts how many times each key is read through the indexer.</summary>
    private sealed class CountingConfiguration(Dictionary<string, string?> values) : IConfiguration
    {
        public Dictionary<string, int> Reads { get; } = [];

        public string? this[string key]
        {
            get
            {
                Reads[key] = Reads.GetValueOrDefault(key) + 1;
                return values.GetValueOrDefault(key);
            }
            set => throw new NotSupportedException();
        }

        public IEnumerable<IConfigurationSection> GetChildren() => [];

        public Microsoft.Extensions.Primitives.IChangeToken GetReloadToken() => throw new NotSupportedException();

        public IConfigurationSection GetSection(string key) => throw new NotSupportedException();
    }
}
