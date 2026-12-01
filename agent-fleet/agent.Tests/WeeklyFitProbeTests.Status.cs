using System.Text.Json;

namespace AgentFleet.Tests;

public sealed partial class WeeklyFitProbeTests : IDisposable
{
    [Fact]
    public void While_the_measurement_is_off_the_setup_has_no_line_and_the_status_has_no_next_window()
    {
        Configure(enabled: false);
        UseNodes(HubNode, WorkerA);
        WeeklyFitProbeService weekly = Weekly(Fit(), Clock(SundayAt(0, 0)));

        WeeklyFitStatus status = weekly.Status();

        Assert.Null(weekly.Check());
        Assert.False(status.Enabled);
        Assert.Null(status.NextWindowStartUtc);
    }

    [Fact]
    public async Task With_the_block_absent_nothing_runs_nothing_is_contacted_and_nothing_is_written()
    {
        UseNodes(HubNode, WorkerA);
        FitProbeService fit = Fit();
        WeeklyFitProbeService weekly = Weekly(fit, Clock(SundayAt(2, 30)));

        await weekly.TickAsync(CancellationToken.None);

        Assert.Empty(fit.List());
        Assert.Empty(_api.Requests);
        Assert.False(File.Exists(StatePath));
        Assert.Null(weekly.Check());
        WeeklyFitStatus status = weekly.Status();
        Assert.False(status.Enabled);
        Assert.Null(status.NextWindowStartUtc);
        Assert.Null(status.LastRunUtc);
    }

    [Fact]
    public void A_state_file_with_an_empty_regression_entry_does_not_break_the_status()
    {
        Configure();
        UseNodes(HubNode, WorkerA);
        FitProbeService fit = Fit();
        File.WriteAllText(StatePath, "{\"regressions\":{\"worker-a\":null}}");

        WeeklyFitStatus status = Weekly(fit, Clock(SundayAt(0, 0))).Status();

        Assert.Null(status.Nodes.Single().Regression);
    }

    [Fact]
    public void The_setup_line_says_no_measurement_has_run_yet()
    {
        Configure();
        UseNodes(HubNode, WorkerA);

        SetupCheck check = Weekly(Fit(), Clock(SundayAt(2, 30))).Check()!;

        Assert.Equal(FleetSetupService.Info, check.Status);
        Assert.Equal("Weekly fit measurement", check.Title);
        Assert.Equal("No weekly measurement has run yet.", check.Detail);
    }

    [Fact]
    public void A_regression_is_a_warning_that_carries_the_reason_text()
    {
        DateTimeOffset since = SundayAt(2, 30);

        SetupCheck check = WeeklyFitCheck.Build(
            [new WeeklyFitNodeStatus("worker-a", "model-x", since, new WeeklyFitRegressionView(since, "the recommended context went from 32768 to 24576"))],
            since);

        Assert.Equal(FleetSetupService.Warn, check.Status);
        Assert.Equal(
            "worker-a (model-x): the recommended context went from 32768 to 24576. Speed only, not coding skill.",
            check.Detail);
    }

    [Fact]
    public void Without_a_regression_the_setup_line_is_ok_and_dated_by_the_last_run()
    {
        SetupCheck check = WeeklyFitCheck.Build([new WeeklyFitNodeStatus("worker-a", "model-x", null, null)], SundayAt(2, 30));

        Assert.Equal(FleetSetupService.Ok, check.Status);
        Assert.Equal("No regression in the last weekly measurement (2026-10-18 UTC).", check.Detail);
    }

    [Fact]
    public void The_status_names_the_next_window_and_only_the_machines_it_covers()
    {
        Configure(day: "Sunday", startHour: 2, hours: 4);
        UseNodes(HubNode, WorkerA, WorkerB, VisionNode, OpenAiNode);

        WeeklyFitStatus status = Weekly(Fit(), Clock(SundayAt(0, 0))).Status();

        Assert.True(status.Enabled);
        Assert.Equal("sunday", status.DayOfWeek);
        Assert.Equal(2, status.StartHour);
        Assert.Equal(4, status.Hours);
        Assert.Equal(SundayAt(2, 0), status.NextWindowStartUtc);
        Assert.Null(status.LastRunUtc);
        Assert.Equal(new[] { "worker-a", "worker-b" }, status.Nodes.Select(node => node.Name));
        Assert.All(status.Nodes, node =>
        {
            Assert.Null(node.LastMeasuredUtc);
            Assert.Null(node.Regression);
        });
    }

    [Fact]
    public void The_weekly_notice_is_plain_text_about_speed_with_the_machine_model_and_numbers()
    {
        string body = WebhookPlanNotifier.Body(new WeeklyFitNotice(
            "worker-a", "model-x", "the recommended context went from 32768 to 24576", SundayAt(2, 30)));

        using JsonDocument json = JsonDocument.Parse(body);
        string text = json.RootElement.GetProperty("text").GetString()!;
        Assert.Equal("weekly-fit-regressed", json.RootElement.GetProperty("event").GetString());
        Assert.Contains("worker-a", text);
        Assert.Contains("model-x", text);
        Assert.Contains("from 32768 to 24576", text);
        Assert.Contains("Speed only, not coding skill.", text);
    }
}
