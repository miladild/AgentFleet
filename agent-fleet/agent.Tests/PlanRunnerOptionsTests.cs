using System.Reflection;
using Microsoft.Extensions.Configuration;

namespace AgentFleet.Tests;

// Pins the defaults and clamps that PlanRunner applies to its settings. The settings now arrive in one PlanRunnerOptions record,
// and the runner must read each of them exactly as the constructor's parameters used to be read.
public sealed class PlanRunnerOptionsTests : IDisposable
{
    private readonly string _plans = Path.Combine(Path.GetTempPath(), "fleet-runner-options-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_plans)) Directory.Delete(_plans, recursive: true);
    }

    // The constructor takes only the store's folder from it, and no plan runs here, so null stands in for the tools.
    private FleetPlanStore NewStore() => new(new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["FLEET_PLANS_DIR"] = _plans }).Build());

    private PlanRunner Build(PlanRunnerOptions options) =>
        new(NewStore(), null!, new FakeStepAgent((_, _, _) => Task.FromResult("ok")),
            Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, options);

    private static T Field<T>(PlanRunner runner, string name) =>
        (T)typeof(PlanRunner).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(runner)!;

    [Fact]
    public void Record_defaults_are_the_runner_defaults()
    {
        var options = new PlanRunnerOptions();

        Assert.Null(options.AttemptTimeout);
        Assert.Equal(3, options.RoundsPerRung);
        Assert.Null(options.StepClock);
        Assert.False(options.StepGuidance);
        Assert.Equal(FailFirstMode.Off, options.FailFirst);
        Assert.Equal(TestFirstMode.Off, options.TestFirst);
        Assert.Null(options.EditCheck);
        Assert.Null(options.Harness);
    }

    [Fact]
    public void Runner_built_from_default_options_uses_the_default_settings()
    {
        PlanRunner runner = Build(new PlanRunnerOptions());

        Assert.Equal(PlanRunnerOptions.DefaultAttemptTimeout, Field<TimeSpan>(runner, "_attemptTimeout"));
        Assert.Equal(PlanRunnerOptions.DefaultStepClock, Field<TimeSpan>(runner, "_stepClock"));
        Assert.Equal(3, Field<int>(runner, "_roundsPerRung"));
        Assert.Equal(new EditCheckSettings(), Field<EditCheckSettings>(runner, "_editCheck"));
        Assert.Equal(new HarnessOptions(), Field<HarnessOptions>(runner, "_harness"));
        Assert.False(Field<bool>(runner, "_stepGuidance"));
        Assert.Equal(FailFirstMode.Off, Field<FailFirstMode>(runner, "_failFirstMode"));
        Assert.Equal(TestFirstMode.Off, Field<TestFirstMode>(runner, "_testFirstMode"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void Rounds_per_rung_below_one_is_raised_to_one(int requested)
    {
        PlanRunner runner = Build(new PlanRunnerOptions { RoundsPerRung = requested });

        Assert.Equal(1, Field<int>(runner, "_roundsPerRung"));
    }

    [Fact]
    public void Rounds_per_rung_above_one_is_kept()
    {
        PlanRunner runner = Build(new PlanRunnerOptions { RoundsPerRung = 7 });

        Assert.Equal(7, Field<int>(runner, "_roundsPerRung"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(-1)]
    public void Step_clock_falls_back_to_the_default_unless_it_is_above_zero(int? minutes)
    {
        TimeSpan? clock = minutes is { } value ? TimeSpan.FromMinutes(value) : null;
        PlanRunner runner = Build(new PlanRunnerOptions { StepClock = clock });

        Assert.Equal(PlanRunnerOptions.DefaultStepClock, Field<TimeSpan>(runner, "_stepClock"));
    }

    [Fact]
    public void Step_clock_above_zero_is_kept()
    {
        PlanRunner runner = Build(new PlanRunnerOptions { StepClock = TimeSpan.FromHours(2) });

        Assert.Equal(TimeSpan.FromHours(2), Field<TimeSpan>(runner, "_stepClock"));
    }

    [Fact]
    public void Attempt_timeout_is_the_given_value_or_the_default_when_null()
    {
        PlanRunner given = Build(new PlanRunnerOptions { AttemptTimeout = TimeSpan.FromMinutes(5) });
        PlanRunner absent = Build(new PlanRunnerOptions { AttemptTimeout = null });

        Assert.Equal(TimeSpan.FromMinutes(5), Field<TimeSpan>(given, "_attemptTimeout"));
        Assert.Equal(PlanRunnerOptions.DefaultAttemptTimeout, Field<TimeSpan>(absent, "_attemptTimeout"));
    }

    [Fact]
    public void Switches_and_settings_objects_are_passed_through()
    {
        var editCheck = new EditCheckSettings { Enabled = false };
        var harness = new HarnessOptions(EnableNewPrintCheck: false);
        PlanRunner runner = Build(new PlanRunnerOptions
        {
            StepGuidance = true,
            FailFirst = FailFirstMode.Warn,
            TestFirst = TestFirstMode.On,
            EditCheck = editCheck,
            Harness = harness
        });

        Assert.True(Field<bool>(runner, "_stepGuidance"));
        Assert.Equal(FailFirstMode.Warn, Field<FailFirstMode>(runner, "_failFirstMode"));
        Assert.Equal(TestFirstMode.On, Field<TestFirstMode>(runner, "_testFirstMode"));
        Assert.Same(editCheck, Field<EditCheckSettings>(runner, "_editCheck"));
        Assert.Same(harness, Field<HarnessOptions>(runner, "_harness"));
    }

    [Fact]
    public void Legacy_parameter_constructor_builds_the_same_settings_as_the_record()
    {
        var logger = Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
        var agent = new FakeStepAgent((_, _, _) => Task.FromResult("ok"));

        var legacy = new PlanRunner(NewStore(), null!, agent, logger, TimeSpan.FromMinutes(5), roundsPerRung: 0, stepClock: TimeSpan.Zero);
        PlanRunner record = Build(new PlanRunnerOptions
        {
            AttemptTimeout = TimeSpan.FromMinutes(5),
            RoundsPerRung = 0,
            StepClock = TimeSpan.Zero
        });

        Assert.Equal(Field<TimeSpan>(record, "_attemptTimeout"), Field<TimeSpan>(legacy, "_attemptTimeout"));
        Assert.Equal(Field<int>(record, "_roundsPerRung"), Field<int>(legacy, "_roundsPerRung"));
        Assert.Equal(Field<TimeSpan>(record, "_stepClock"), Field<TimeSpan>(legacy, "_stepClock"));
        Assert.Equal(1, Field<int>(legacy, "_roundsPerRung"));
        Assert.Equal(PlanRunnerOptions.DefaultStepClock, Field<TimeSpan>(legacy, "_stepClock"));
    }
}
