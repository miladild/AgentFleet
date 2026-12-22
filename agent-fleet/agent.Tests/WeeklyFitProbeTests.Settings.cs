using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

public sealed partial class WeeklyFitProbeTests : IDisposable
{
    [Theory]
    [InlineData("Monday", "monday")]
    [InlineData("  FRIDAY ", "friday")]
    [InlineData("someday", "sunday")]
    [InlineData("1", "sunday")]
    [InlineData(null, "sunday")]
    public void A_day_name_is_kept_in_lower_case_and_anything_else_means_sunday(string? day, string expected) =>
        Assert.Equal(expected, new FleetWeeklyProbeConfig(true, day!, 2, 4).Normalized().DayOfWeek);

    [Theory]
    [InlineData(0, 0)]
    [InlineData(23, 23)]
    [InlineData(24, 2)]
    [InlineData(-1, 2)]
    public void The_start_hour_is_kept_between_0_and_23_and_otherwise_means_2(int hour, int expected) =>
        Assert.Equal(expected, new FleetWeeklyProbeConfig(StartHour: hour).Normalized().StartHour);

    [Theory]
    [InlineData(1, 1)]
    [InlineData(12, 12)]
    [InlineData(0, 4)]
    [InlineData(13, 4)]
    public void The_window_length_is_kept_between_1_and_12_hours_and_otherwise_means_4(int hours, int expected) =>
        Assert.Equal(expected, new FleetWeeklyProbeConfig(Hours: hours).Normalized().Hours);

    [Fact]
    public void The_weekly_probe_is_off_with_defaults_when_the_file_has_no_block()
    {
        File.WriteAllText(Path.Combine(_directory, "fleet.config.json"), ConfigJson(string.Empty));

        FleetWeeklyProbeConfig settings = new FleetConfigStore(_configuration).Current.WeeklyProbeSettings;

        Assert.False(settings.Enabled);
        Assert.Equal(new FleetWeeklyProbeConfig(), settings);
    }

    [Fact]
    public void Invalid_values_in_the_file_fall_back_to_defaults_and_a_saved_block_survives_a_reopen()
    {
        File.WriteAllText(
            Path.Combine(_directory, "fleet.config.json"),
            ConfigJson(",\"weeklyProbe\":{\"enabled\":true,\"dayOfWeek\":\"Friday\",\"startHour\":99,\"hours\":0}"));
        Assert.Equal(
            new FleetWeeklyProbeConfig(true, "friday", 2, 4),
            new FleetConfigStore(_configuration).Current.WeeklyProbeSettings);

        var store = new FleetConfigStore(_configuration);
        store.Save(store.Current with { WeeklyProbe = new FleetWeeklyProbeConfig(true, "saturday", 23, 12) });

        Assert.Equal(
            new FleetWeeklyProbeConfig(true, "saturday", 23, 12),
            new FleetConfigStore(_configuration).Current.WeeklyProbeSettings);
    }

    private static string ConfigJson(string extra) =>
        "{\"triageModel\":\"t\",\"mode\":\"conservative\",\"planModeEnabled\":false,\"nodes\":[{\"name\":\"hub\"," +
        "\"url\":\"http://127.0.0.1:11434/v1\",\"model\":\"m\",\"purpose\":\"local\",\"tier\":\"heavy\",\"fallback\":true}]," +
        "\"tools\":{}" + extra + "}";

    private void UseNodes(params FleetNodeConfig[] nodes) =>
        _options.ReplaceNodes(_configStore.Save(_configStore.Current with { Nodes = nodes }));

    private void Configure(bool enabled = true, string day = "sunday", int startHour = 2, int hours = 4) =>
        _configStore.Save(_configStore.Current with { WeeklyProbe = new FleetWeeklyProbeConfig(enabled, day, startHour, hours) });

    private FitProbeService Fit(LabJobGate? longJobs = null)
    {
        var fit = new FitProbeService(new FitProbeDependencies(_options, _plans, _configStore, TestHttpClientFactory.Shared(_api), longJobs), _configuration,
            NullLogger<FitProbeService>.Instance, _measuringMachines);
        var watch = new MeasurementWatch(fit);
        watch.Listen();
        _watches.Add(watch);
        return fit;
    }

    private WeeklyFitProbeService Weekly(FitProbeService fit, TimeProvider clock, IWeeklyFitNoticeSender? sender = null)
    {
        var weekly = new WeeklyFitProbeService(fit, new FitProbeDependencies(_options, _plans, _configStore, TestHttpClientFactory.Shared(_api)), clock, sender, NullLogger.Instance);
        // The weekly service listens to the measurements from its construction on, so the watch goes behind it again.
        _watches.Single(watch => watch.Fit == fit).Listen();
        return weekly;
    }

    // A clock at the real time, with the window set to open at this hour on this weekday for twelve hours. The probe stamps
    // its history with the real time, so a clock started from it keeps the history's age in step, and each week after is
    // inside the window too.
}
