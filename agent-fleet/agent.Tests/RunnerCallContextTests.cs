using Microsoft.Extensions.AI;

namespace AgentFleet.Tests;

/// <summary>Pins the keys, the writing, the reading (including what a missing or wrong value reads as) and the stripping of the plan runner's side channel.</summary>
public sealed class RunnerCallContextTests
{
    private static readonly string[] SixKeys =
    [
        "fleet.runner.tier",
        "fleet.runner.machine",
        "fleet.runner.role",
        "fleet.runner.dispute",
        "fleet.runner.web",
        "fleet.runner.activity"
    ];

    private static ChatOptions WithProperties(params (string Key, object? Value)[] entries)
    {
        var properties = new AdditionalPropertiesDictionary();
        foreach ((string key, object? value) in entries)
        {
            properties[key] = value;
        }

        return new ChatOptions { AdditionalProperties = properties };
    }

    [Fact]
    public void Keys_KeepTheirValues()
    {
        Assert.Equal("fleet.runner.tier", FleetRoutingChatClient.RunnerTierKey);
        Assert.Equal("fleet.runner.machine", FleetRoutingChatClient.RunnerMachineKey);
        Assert.Equal("fleet.runner.role", FleetRoutingChatClient.RunnerRoleKey);
        Assert.Equal("fleet.runner.dispute", FleetRoutingChatClient.RunnerDisputeKey);
        Assert.Equal("fleet.runner.web", FleetRoutingChatClient.RunnerWebKey);
        Assert.Equal("fleet.runner.activity", StepToolActivity.Key);
    }

    [Fact]
    public void Write_TierOnly_WritesOnlyTheTier()
    {
        AdditionalPropertiesDictionary properties = RunnerCallContext.Write(new RunnerCallRequest("standard", null, null, false, false), null);

        Assert.Equal(new[] { "fleet.runner.tier" }, properties.Keys.ToArray());
        Assert.Equal("standard", properties[FleetRoutingChatClient.RunnerTierKey]);
    }

    [Fact]
    public void Write_NoRole_WritesMachineActivityAndBothFlags()
    {
        var activity = new StepToolActivity();

        AdditionalPropertiesDictionary properties = RunnerCallContext.Write(new RunnerCallRequest("heavy", "worker", null, true, true), activity);

        Assert.Equal(SixKeys.Where(key => key != "fleet.runner.role").Order(), properties.Keys.Order());
        Assert.Equal("heavy", properties[FleetRoutingChatClient.RunnerTierKey]);
        Assert.Equal("worker", properties[FleetRoutingChatClient.RunnerMachineKey]);
        Assert.Same(activity, properties[StepToolActivity.Key]);
        Assert.Equal(true, properties[FleetRoutingChatClient.RunnerDisputeKey]);
        Assert.Equal(true, properties[FleetRoutingChatClient.RunnerWebKey]);
    }

    [Fact]
    public void Write_RoleSuppressesDisputeAndWeb()
    {
        AdditionalPropertiesDictionary properties = RunnerCallContext.Write(new RunnerCallRequest("standard", null, "check-audit", true, true), null);

        Assert.Equal(new[] { "fleet.runner.tier", "fleet.runner.role" }, properties.Keys.ToArray());
    }

    [Fact]
    public void Write_BlankMachineAndRole_AreOmitted_ButBlankRoleStillAllowsFlags()
    {
        AdditionalPropertiesDictionary plain = RunnerCallContext.Write(new RunnerCallRequest("standard", "   ", "  ", false, false), null);
        Assert.Equal(new[] { "fleet.runner.tier" }, plain.Keys.ToArray());

        AdditionalPropertiesDictionary flagged = RunnerCallContext.Write(new RunnerCallRequest("standard", null, "  ", true, true), null);
        Assert.Equal(new[] { "fleet.runner.tier", "fleet.runner.dispute", "fleet.runner.web" }, flagged.Keys.ToArray());
    }

    [Fact]
    public void Tier_MissingOrNonString_ReadsAsNull_AndIsNotTrimmed()
    {
        Assert.Null(RunnerCallContext.Tier(null));
        Assert.Null(RunnerCallContext.Tier(new ChatOptions()));
        Assert.Null(RunnerCallContext.Tier(WithProperties((FleetRoutingChatClient.RunnerTierKey, 5))));
        Assert.Null(RunnerCallContext.Tier(WithProperties((FleetRoutingChatClient.RunnerTierKey, null))));
        Assert.Equal("light", RunnerCallContext.Tier(WithProperties((FleetRoutingChatClient.RunnerTierKey, "light"))));
        Assert.Equal("  ", RunnerCallContext.Tier(WithProperties((FleetRoutingChatClient.RunnerTierKey, "  "))));
    }

    [Fact]
    public void Machine_BlankOrWrongType_ReadsAsNull()
    {
        Assert.Null(RunnerCallContext.Machine(null));
        Assert.Null(RunnerCallContext.Machine(WithProperties((FleetRoutingChatClient.RunnerMachineKey, 5))));
        Assert.Null(RunnerCallContext.Machine(WithProperties((FleetRoutingChatClient.RunnerMachineKey, "  "))));
        Assert.Equal("worker", RunnerCallContext.Machine(WithProperties((FleetRoutingChatClient.RunnerMachineKey, "worker"))));
    }

    [Fact]
    public void Role_BlankOrWrongType_ReadsAsNull()
    {
        Assert.Null(RunnerCallContext.Role(null));
        Assert.Null(RunnerCallContext.Role(WithProperties((FleetRoutingChatClient.RunnerRoleKey, 5))));
        Assert.Null(RunnerCallContext.Role(WithProperties((FleetRoutingChatClient.RunnerRoleKey, ""))));
        Assert.Null(RunnerCallContext.Role(WithProperties((FleetRoutingChatClient.RunnerRoleKey, "  "))));
        Assert.Equal("check-audit", RunnerCallContext.Role(WithProperties((FleetRoutingChatClient.RunnerRoleKey, "check-audit"))));
    }

    [Fact]
    public void Flags_CountOnlyTheBooleanTrue()
    {
        Assert.False(RunnerCallContext.WebOffered(null));
        Assert.False(RunnerCallContext.DisputeOffered(null));
        Assert.True(RunnerCallContext.WebOffered(WithProperties((FleetRoutingChatClient.RunnerWebKey, true))));
        Assert.True(RunnerCallContext.DisputeOffered(WithProperties((FleetRoutingChatClient.RunnerDisputeKey, true))));
        Assert.False(RunnerCallContext.WebOffered(WithProperties((FleetRoutingChatClient.RunnerWebKey, false))));
        Assert.False(RunnerCallContext.WebOffered(WithProperties((FleetRoutingChatClient.RunnerWebKey, "true"))));
        Assert.False(RunnerCallContext.DisputeOffered(WithProperties((FleetRoutingChatClient.RunnerDisputeKey, "true"))));
    }

    [Fact]
    public void Activity_OnlyTheStepToolActivityType_Counts()
    {
        var activity = new StepToolActivity();

        Assert.Null(RunnerCallContext.Activity(null));
        Assert.Null(RunnerCallContext.Activity(WithProperties((StepToolActivity.Key, "not an activity"))));
        Assert.Same(activity, RunnerCallContext.Activity(WithProperties((StepToolActivity.Key, activity))));
    }

    [Fact]
    public void IsRunnerCall_IsDecidedByTheTierKeyPresenceOnly()
    {
        Assert.False(RunnerCallContext.IsRunnerCall(null));
        Assert.False(RunnerCallContext.IsRunnerCall(new ChatOptions()));
        Assert.False(RunnerCallContext.IsRunnerCall(WithProperties(
            (FleetRoutingChatClient.RunnerRoleKey, "check-audit"),
            (FleetRoutingChatClient.RunnerWebKey, true),
            (StepToolActivity.Key, new StepToolActivity()))));
        Assert.True(RunnerCallContext.IsRunnerCall(WithProperties((FleetRoutingChatClient.RunnerTierKey, "standard"))));
        Assert.True(RunnerCallContext.IsRunnerCall(WithProperties((FleetRoutingChatClient.RunnerTierKey, null))));
        Assert.True(RunnerCallContext.IsRunnerCall(WithProperties((FleetRoutingChatClient.RunnerTierKey, 5))));
    }

    [Fact]
    public void TryRawValues_ReportPresenceWhateverTheType()
    {
        Assert.False(RunnerCallContext.TryTierValue(null, out _));
        Assert.True(RunnerCallContext.TryTierValue(WithProperties((FleetRoutingChatClient.RunnerTierKey, 5)), out object? tier));
        Assert.Equal(5, tier);
        Assert.True(RunnerCallContext.TryRoleValue(WithProperties((FleetRoutingChatClient.RunnerRoleKey, null)), out object? role));
        Assert.Null(role);
        Assert.False(RunnerCallContext.TryRoleValue(new ChatOptions(), out _));
    }

    [Fact]
    public void Strip_WithNoRunnerKey_ReturnsTheSameInstance()
    {
        Assert.Null(RunnerCallContext.Strip(null));

        var plain = new ChatOptions();
        Assert.Same(plain, RunnerCallContext.Strip(plain));

        var other = WithProperties(("other.key", "kept"));
        Assert.Same(other, RunnerCallContext.Strip(other));
    }

    [Fact]
    public void Strip_RemovesEachOfTheSixKeys_WhicheverIsPresent()
    {
        foreach (string key in SixKeys)
        {
            object? value = key switch
            {
                "fleet.runner.tier" => "standard",
                "fleet.runner.activity" => new StepToolActivity(),
                _ => true
            };
            ChatOptions options = WithProperties((key, value), ("other.key", "kept"));

            ChatOptions? cleaned = RunnerCallContext.Strip(options);

            Assert.NotNull(cleaned);
            Assert.Equal(new[] { "other.key" }, cleaned!.AdditionalProperties!.Keys.ToArray());
        }
    }

    [Fact]
    public void Strip_ReturnsACloneAndLeavesTheOriginalUntouched()
    {
        ChatOptions options = WithProperties(
            (FleetRoutingChatClient.RunnerTierKey, "heavy"),
            (FleetRoutingChatClient.RunnerRoleKey, "check-audit"),
            ("other.key", "kept"));
        options.MaxOutputTokens = 7;

        ChatOptions? cleaned = RunnerCallContext.Strip(options);

        Assert.NotSame(options, cleaned);
        Assert.Equal(7, cleaned!.MaxOutputTokens);
        Assert.Equal(new[] { "other.key" }, cleaned.AdditionalProperties!.Keys.ToArray());
        Assert.Equal(new[] { "fleet.runner.tier", "fleet.runner.role", "other.key" }, options.AdditionalProperties!.Keys.ToArray());
    }
}
