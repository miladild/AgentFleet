namespace AgentFleet.Tests;

// Pins the defaults and clamps of the plan runner's settings. They are applied when the PlanRunnerOptions record is built,
// so each test reads the value back from the record.
public sealed class PlanRunnerOptionsTests
{
    [Fact]
    public void Record_defaults_are_the_runner_defaults()
    {
        var options = new PlanRunnerOptions();

        Assert.Equal(PlanRunnerOptions.DefaultAttemptTimeout, options.AttemptTimeout);
        Assert.Equal(3, options.RoundsPerRung);
        Assert.Equal(PlanRunnerOptions.DefaultStepClock, options.StepClock);
        Assert.False(options.StepGuidance);
        Assert.Equal(FailFirstMode.Off, options.FailFirst);
        Assert.Equal(TestFirstMode.Off, options.TestFirst);
        Assert.Equal(new EditCheckSettings(), options.EditCheck);
        Assert.Equal(new HarnessOptions(), options.Harness);
    }

    [Fact]
    public void Attempt_timeout_is_kept_as_given()
    {
        Assert.Equal(TimeSpan.FromMinutes(5), new PlanRunnerOptions { AttemptTimeout = TimeSpan.FromMinutes(5) }.AttemptTimeout);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void Rounds_per_rung_below_one_is_raised_to_one(int requested)
    {
        Assert.Equal(1, new PlanRunnerOptions { RoundsPerRung = requested }.RoundsPerRung);
    }

    [Fact]
    public void Rounds_per_rung_above_one_is_kept()
    {
        Assert.Equal(7, new PlanRunnerOptions { RoundsPerRung = 7 }.RoundsPerRung);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Step_clock_not_above_zero_falls_back_to_the_default(int minutes)
    {
        var options = new PlanRunnerOptions { StepClock = TimeSpan.FromMinutes(minutes) };

        Assert.Equal(PlanRunnerOptions.DefaultStepClock, options.StepClock);
    }

    [Fact]
    public void Step_clock_above_zero_is_kept()
    {
        Assert.Equal(TimeSpan.FromHours(2), new PlanRunnerOptions { StepClock = TimeSpan.FromHours(2) }.StepClock);
    }

    [Fact]
    public void Switches_and_settings_objects_are_passed_through()
    {
        var editCheck = new EditCheckSettings { Enabled = false };
        var harness = new HarnessOptions(EnableNewPrintCheck: false);
        var options = new PlanRunnerOptions
        {
            StepGuidance = true,
            FailFirst = FailFirstMode.Warn,
            TestFirst = TestFirstMode.On,
            EditCheck = editCheck,
            Harness = harness
        };

        Assert.True(options.StepGuidance);
        Assert.Equal(FailFirstMode.Warn, options.FailFirst);
        Assert.Equal(TestFirstMode.On, options.TestFirst);
        Assert.Same(editCheck, options.EditCheck);
        Assert.Same(harness, options.Harness);
    }
}
