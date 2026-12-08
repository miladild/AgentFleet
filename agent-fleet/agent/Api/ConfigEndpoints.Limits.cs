namespace AgentFleet;

/// <summary>The plan-run limits as the config read and save responses show them.</summary>
internal static partial class ConfigEndpoints
{
    /// <summary>
    /// The limits block of a config response: "limits" as saved (each key present, null when the config does not set it),
    /// "limitsInEffect" with each limit's value and source, and "limitRanges" with each limit's range, built-in default and
    /// what applies when the config leaves it out (the environment value or the default).
    /// </summary>
    internal static LimitsPayload LimitsPayloadOf(FleetConfig config, FleetSettings? environment)
    {
        FleetSettings settings = environment ?? FleetSettings.Defaults;
        PlanLimits inEffect = PlanLimits.Resolve(config.Limits, settings);
        PlanLimits fallback = PlanLimits.Resolve(null, settings);
        Dictionary<string, int?> saved = PlanLimitRanges.All.ToDictionary(range => range.Name, range => range.Of(config.Limits), StringComparer.Ordinal);
        Dictionary<string, object> effect = PlanLimitRanges.All.ToDictionary(range => range.Name, range =>
        {
            PlanLimit limit = inEffect.Named(range.Name);
            return (object)new { value = limit.Value, source = limit.Source };
        }, StringComparer.Ordinal);
        Dictionary<string, object> ranges = PlanLimitRanges.All.ToDictionary(range => range.Name, range =>
        {
            PlanLimit whenUnset = fallback.Named(range.Name);
            return (object)new
            {
                min = range.Min,
                max = range.Max,
                @default = range.Default,
                unit = range.Unit,
                environmentKey = range.EnvironmentKey,
                fallback = new { value = whenUnset.Value, source = whenUnset.Source }
            };
        }, StringComparer.Ordinal);
        return new LimitsPayload(saved, effect, ranges);
    }

    /// <summary>The three limit maps of a config response.</summary>
    internal sealed record LimitsPayload(IReadOnlyDictionary<string, int?> Limits, IReadOnlyDictionary<string, object> InEffect, IReadOnlyDictionary<string, object> Ranges);
}
