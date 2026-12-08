namespace AgentFleet;

/// <summary>The test writer of a tests-first plan as the config read and save responses show it.</summary>
internal static partial class ConfigEndpoints
{
    /// <summary>
    /// The "testWriter" block of a config response: the setting as saved (null when unset), the built-in default, the choice in
    /// effect with its source (setting or default), and what the automatic writer picks now: the hub, the heavy-tier node used when
    /// the hub is not allowed, and whether the hub mode allows the hub at all (a plan's recovery scope can still turn it away).
    /// </summary>
    internal static object TestWriterPayloadOf(FleetConfig config)
    {
        TestWriterChoice inEffect = TestWriterChoice.Resolve(config.Plan?.TestWriterNode);
        string? hub = config.Nodes.FirstOrDefault(node => node.Fallback)?.Name;
        string? heavy = config.Nodes.FirstOrDefault(node => !node.Fallback && !node.Vision && node.Tier == FleetTiers.Heavy)?.Name;
        bool hubAllowed = string.Equals(config.Mode, nameof(FleetMode.Aggressive), StringComparison.OrdinalIgnoreCase);
        return new
        {
            setting = config.Plan?.TestWriterNode,
            @default = FleetPlanConfig.DefaultTestWriter,
            inEffect = new { value = inEffect.Value, source = inEffect.Source },
            automatic = new { hub, heavyNode = heavy, hubAllowed }
        };
    }
}
