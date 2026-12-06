using Microsoft.Extensions.AI;

namespace AgentFleet;

/// <summary>
/// The plan runner's side channel into the chat pipeline. The runner puts these values in ChatOptions.AdditionalProperties
/// under the keys named on FleetRoutingChatClient (and StepToolActivity.Key); this type is the one place that writes them,
/// reads them and removes them before a request reaches a model server. The keys and their value types are unchanged.
/// Two kinds of reading are kept apart on purpose: "is this a runner call" is decided by the presence of the tier key alone
/// (IsRunnerCall), while each value is read only when it has the expected type, and a missing or wrong value reads as null or false.
/// </summary>
internal static class RunnerCallContext
{
    // Every key the runner writes. Strip removes all of them, so a key added here is also removed before a model request.
    private static readonly string[] AllKeys =
    [
        FleetRoutingChatClient.RunnerTierKey,
        FleetRoutingChatClient.RunnerMachineKey,
        FleetRoutingChatClient.RunnerRoleKey,
        FleetRoutingChatClient.RunnerDisputeKey,
        FleetRoutingChatClient.RunnerWebKey,
        StepToolActivity.Key
    ];

    /// <summary>
    /// The properties one step request carries. The tier is always written (even when it is null); the others only when set.
    /// The dispute and web flags are written only for a request that is not a role request.
    /// </summary>
    internal static AdditionalPropertiesDictionary Write(RunnerCallRequest request, StepToolActivity? activity)
    {
        (string tier, string? machine, string? role, bool offerDispute, bool offerWeb) = request;
        var properties = new AdditionalPropertiesDictionary { [FleetRoutingChatClient.RunnerTierKey] = tier };
        if (activity is not null)
        {
            properties[StepToolActivity.Key] = activity;
        }

        if (!string.IsNullOrWhiteSpace(machine))
        {
            properties[FleetRoutingChatClient.RunnerMachineKey] = machine;
        }

        if (!string.IsNullOrWhiteSpace(role))
        {
            properties[FleetRoutingChatClient.RunnerRoleKey] = role;
        }

        if (offerDispute && string.IsNullOrWhiteSpace(role))
        {
            properties[FleetRoutingChatClient.RunnerDisputeKey] = true;
        }

        if (offerWeb && string.IsNullOrWhiteSpace(role))
        {
            properties[FleetRoutingChatClient.RunnerWebKey] = true;
        }

        return properties;
    }

    /// <summary>True when the request came from the plan runner. Decided by key presence only, whatever the value holds.</summary>
    internal static bool IsRunnerCall(ChatOptions? options) =>
        options?.AdditionalProperties?.ContainsKey(FleetRoutingChatClient.RunnerTierKey) == true;

    /// <summary>The requested tier: null when the key is missing or does not hold a string. Not trimmed, not checked for blanks.</summary>
    internal static string? Tier(ChatOptions? options) =>
        TryRaw(options, FleetRoutingChatClient.RunnerTierKey, out object? value) && value is string tier ? tier : null;

    /// <summary>The explicit machine: null when the key is missing, is not a string, or is blank.</summary>
    internal static string? Machine(ChatOptions? options) =>
        TryRaw(options, FleetRoutingChatClient.RunnerMachineKey, out object? value) && value is string machine && !string.IsNullOrWhiteSpace(machine)
            ? machine
            : null;

    /// <summary>The step role: null when the key is missing, is not a string, or is blank.</summary>
    internal static string? Role(ChatOptions? options) =>
        TryRaw(options, FleetRoutingChatClient.RunnerRoleKey, out object? value) && value is string role && !string.IsNullOrWhiteSpace(role)
            ? role
            : null;

    /// <summary>True only when the dispute flag holds the boolean true.</summary>
    internal static bool DisputeOffered(ChatOptions? options) =>
        TryRaw(options, FleetRoutingChatClient.RunnerDisputeKey, out object? value) && value is true;

    /// <summary>True only when the web flag holds the boolean true.</summary>
    internal static bool WebOffered(ChatOptions? options) =>
        TryRaw(options, FleetRoutingChatClient.RunnerWebKey, out object? value) && value is true;

    /// <summary>The step's round counter, or null when the key is missing or holds another type. Read before Strip removes the key (it adds up what Ollama reports for each call; see StepToolActivity.DescribeModelCalls).</summary>
    internal static StepToolActivity? Activity(ChatOptions? options) =>
        TryRaw(options, StepToolActivity.Key, out object? value) ? value as StepToolActivity : null;

    /// <summary>
    /// The raw tier value for diagnostics tags, whatever its type. The result is false when the key is missing,
    /// so the caller sets no tag; when true, the caller tags the value as it is.
    /// </summary>
    internal static bool TryTierValue(ChatOptions? options, out object? value) =>
        TryRaw(options, FleetRoutingChatClient.RunnerTierKey, out value);

    /// <summary>The raw role value for diagnostics tags, whatever its type (see TryTierValue).</summary>
    internal static bool TryRoleValue(ChatOptions? options, out object? value) =>
        TryRaw(options, FleetRoutingChatClient.RunnerRoleKey, out value);

    /// <summary>
    /// The tier for a model call's telemetry tag. A caller that passes the options directly is read from them; a call routed
    /// from the plan runner has its options stripped, so its tier is read from the telemetry the router carried (see EnterTelemetry).
    /// </summary>
    internal static bool TryTelemetryTier(ChatOptions? options, out object? value)
    {
        if (TryTierValue(options, out value))
        {
            return true;
        }

        Telemetry? carried = Carried.Current;
        value = carried?.Tier;
        return carried?.HasTier == true;
    }

    /// <summary>The role for a model call's telemetry tag, read as TryTelemetryTier reads the tier.</summary>
    internal static bool TryTelemetryRole(ChatOptions? options, out object? value)
    {
        if (TryRoleValue(options, out value))
        {
            return true;
        }

        Telemetry? carried = Carried.Current;
        value = carried?.Role;
        return carried?.HasRole == true;
    }

    /// <summary>
    /// The tier and role a model call's telemetry tags need, read from the runner's options before Strip removes them.
    /// Null for a call that is not from the plan runner.
    /// </summary>
    internal static Telemetry? TelemetryOf(ChatOptions? options)
    {
        if (!IsRunnerCall(options))
        {
            return null;
        }

        bool hasTier = TryTierValue(options, out object? tier);
        bool hasRole = TryRoleValue(options, out object? role);
        return new Telemetry(hasTier, tier, hasRole, role);
    }

    /// <summary>
    /// Makes the given values visible to the model clients below the router, for the calls made while the returned scope is
    /// open, and restores the previous values when it is disposed. Null clears them, so a call that is not from the runner
    /// never sees another call's tags. The values are carried beside the request, never written into its options, so they
    /// cannot be serialised into a model request. Open it only around a call into the router's model client, after Strip has
    /// been read; the router opens it around each awaited call and disposes it in the same method.
    /// </summary>
    internal static IDisposable EnterTelemetry(Telemetry? telemetry) =>
        telemetry is null ? Carried.Suspend() : Carried.Push(telemetry);

    /// <summary>The tags a runner call's model calls record: the tier and role the runner set, each present only when its key was present.</summary>
    /// <param name="HasTier">Whether the runner set a tier.</param>
    /// <param name="Tier">The tier value as set.</param>
    /// <param name="HasRole">Whether the runner set a role.</param>
    /// <param name="Role">The role value as set.</param>
    /// <param name="Round">The step's round, which the last client before the model server tells what the sent prefix looked like (see PrefixDiagnostics); null when none.</param>
    /// <param name="Injection">The context block the router put into this request, so the last client can tell it from the other system messages; null when none.</param>
    internal sealed record Telemetry(bool HasTier, object? Tier, bool HasRole, object? Role, StepToolActivity? Round = null, string? Injection = null);

    /// <summary>The telemetry the router carried for the call now being made, or null when the call is not from the plan runner.</summary>
    internal static Telemetry? CurrentTelemetry => Carried.Current;

    private static readonly AmbientScope<Telemetry> Carried = new();

    /// <summary>
    /// The options with every runner key removed, or the same instance when none is present. The caller passes the result on
    /// to a model request, so this must run before any model call. The original options are never changed.
    /// </summary>
    internal static ChatOptions? Strip(ChatOptions? options)
    {
        if (options?.AdditionalProperties is not { } properties || !AllKeys.Any(properties.ContainsKey))
        {
            return options;
        }

        ChatOptions cleaned = options.Clone();
        foreach (string key in AllKeys)
        {
            cleaned.AdditionalProperties!.Remove(key);
        }

        return cleaned;
    }

    private static bool TryRaw(ChatOptions? options, string key, out object? value)
    {
        value = null;
        return options?.AdditionalProperties is { } properties && properties.TryGetValue(key, out value);
    }
}
