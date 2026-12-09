namespace AgentFleet.Tests;

public sealed class HarnessOptionsTests
{
    [Fact]
    public void Without_settings_every_part_is_on_and_the_limits_are_the_defaults()
    {
        HarnessOptions options = HarnessOptions.FromSettings(_ => null);

        Assert.True(options.EnableFileGuard && options.EnableContextPacket && options.EnableRevertNotes &&
                    options.EnableBudgetFilter);
        Assert.Equal((10, 4, 6, 24000),
            (options.MaxCallsRepair, options.NudgeAfterReads, options.EndAfterReads, options.MaxPacketTokens));
        Assert.Equal(2, options.UntouchedSendBacks);
        Assert.Equal(5, HarnessOptions.FromSettings(name => name == "FLEET_HARNESS_UNTOUCHED_SEND_BACKS" ? "5" : null).UntouchedSendBacks);
    }

    [Fact]
    public void A_setting_turns_one_part_off_or_changes_one_limit_and_a_bad_value_keeps_the_default()
    {
        var settings = new Dictionary<string, string?>
        {
            ["FLEET_HARNESS_ENABLE_FILE_GUARD"] = "false",
            ["FLEET_HARNESS_MAX_CALLS_REPAIR"] = "12",
            ["FLEET_HARNESS_NUDGE_AFTER_READS"] = "zero",
            ["FLEET_HARNESS_END_AFTER_READS"] = "0"
        };

        HarnessOptions options = HarnessOptions.FromSettings(name => settings.GetValueOrDefault(name));

        Assert.False(options.EnableFileGuard);
        Assert.True(options.EnableContextPacket);
        Assert.Equal(12, options.MaxCallsRepair);
        Assert.Equal(4, options.NudgeAfterReads);
        Assert.Equal(6, options.EndAfterReads);
    }

    [Fact]
    public void A_setting_for_an_option_that_no_longer_exists_is_ignored()
    {
        var settings = new Dictionary<string, string?>
        {
            ["FLEET_HARNESS_ENABLE_STEP_SPLITTER"] = "false",
            ["FLEET_HARNESS_REVIEW_GATE_BLOCKS"] = "true",
            ["FLEET_HARNESS_MAX_CALLS_INITIAL"] = "3",
            ["FLEET_HARNESS_OLLAMA_NUM_CTX"] = "4096",
            ["FLEET_HARNESS_STRUCTURED_CALL_TEMPERATURE"] = "0.2",
            ["FLEET_HARNESS_ENABLE_ARBITER"] = "false",
            ["FLEET_HARNESS_ARBITER_AFTER_ROUNDS"] = "5",
            ["FLEET_HARNESS_ENABLE_FILE_REWRITE"] = "false",
            ["FLEET_HARNESS_REWRITE_ROUNDS"] = "3"
        };

        Assert.Equal(new HarnessOptions(), HarnessOptions.FromSettings(name => settings.GetValueOrDefault(name)));
    }

    [Fact]
    public void The_run_log_line_names_every_option_and_its_value()
    {
        string line = new HarnessOptions(EnableFileGuard: false, MaxCallsRepair: 12).Describe();

        Assert.Contains("EnableFileGuard=off", line, StringComparison.Ordinal);
        Assert.Contains("EnableBudgetFilter=on", line, StringComparison.Ordinal);
        Assert.Contains("MaxCallsRepair=12", line, StringComparison.Ordinal);
        Assert.Contains("MaxPacketTokens=24000", line, StringComparison.Ordinal);
        Assert.DoesNotContain("ReviewGateBlocks", line, StringComparison.Ordinal);
        Assert.DoesNotContain("Arbiter", line, StringComparison.Ordinal);
        Assert.DoesNotContain("Rewrite", line, StringComparison.Ordinal);
        Assert.Contains("EditLoopAfterRuns=3", line, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, 3)]
    [InlineData("5", 5)]
    [InlineData("2", 2)]
    [InlineData("20", 20)]
    [InlineData("0", 0)]
    [InlineData("1", 3)]
    [InlineData("21", 3)]
    [InlineData("-1", 3)]
    [InlineData("abc", 3)]
    public void The_edit_loop_setting_is_three_by_default_zero_turns_it_off_and_a_value_outside_two_to_twenty_keeps_the_default(string? value, int expected)
    {
        HarnessOptions options = HarnessOptions.FromSettings(name => name == "FLEET_HARNESS_EDIT_LOOP_AFTER_RUNS" ? value : null);

        Assert.Equal(expected, options.EditLoopAfterRuns);
    }
}
