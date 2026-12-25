using System.Text.Json;
using Microsoft.Extensions.AI;

namespace AgentFleet;

/// <summary>
/// Chooses the node that serves a request: the plan's tier, the step's machine, the image route, or the triage classifier.
/// </summary>
internal sealed partial class FleetRoutingChatClient
{
    // The new question and the two exchanges before it: enough to place a short follow-up such as "and the other one?".
    private const int TriageMessageCount = 5;

    private void RecordRoute(FleetRouteTarget target, PlanGateResult gate, string? runnerTier, string routeReason) =>
        _journal?.RecordRoute(
            target.Node.Name,
            runnerTier ?? target.Node.Tier,
            gate.Phase.ToString(),
            routeReason);

    private async Task<(FleetRouteTarget Target, string Reason)> SelectTargetWithJournalAsync(
        IReadOnlyList<ChatMessage> messages,
        PlanGateResult gate,
        string? runnerTier,
        string? runnerMachine,
        CancellationToken cancellationToken)
    {
        try
        {
            if (runnerTier is null)
            {
                FleetRouteTarget target = await SelectTargetAsync(messages, gate, cancellationToken);
                return (target, gate.Phase == PlanPhase.Planning ? "planning" : "routed");
            }

            if (runnerMachine is null)
            {
                return await SelectTierTargetAsync(runnerTier, cancellationToken);
            }

            return SelectMachineTarget(runnerTier, runnerMachine);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            _journal?.RecordError(null, "route selection", exception.Message);
            throw;
        }
    }

    // A plan step that names a tier but no machine: in aggressive hub mode the hub takes it, otherwise the tier's node does.
    private async Task<(FleetRouteTarget Target, string Reason)> SelectTierTargetAsync(string runnerTier, CancellationToken cancellationToken)
    {
        if (_modeService.Mode == FleetMode.Aggressive)
        {
            string reason = $"plan step ({runnerTier}), aggressive hub mode";
            _activityLog.Record(_fallback.Node.Name, reason);
            return (_fallback, reason);
        }

        return (await PickForTierAsync(runnerTier, cancellationToken), $"plan step ({runnerTier})");
    }

    // A plan step that names a machine: that machine must be a configured text node.
    private (FleetRouteTarget Target, string Reason) SelectMachineTarget(string runnerTier, string runnerMachine)
    {
        if (!_byName.TryGetValue(runnerMachine, out FleetRouteTarget? selected) || selected.Node.Vision)
        {
            throw new InvalidOperationException($"Plan step machine '{runnerMachine}' is not a configured text machine.");
        }

        string selectedReason = $"plan step ({runnerTier}), selected machine ({runnerMachine})";
        _activityLog.Record(selected.Node.Name, selectedReason);
        return (selected, selectedReason);
    }

    // Picks the node for one model call: plan mode first, then a continued tool round, then an image, then the triage classifier.
    private async Task<FleetRouteTarget> SelectTargetAsync(
        IReadOnlyList<ChatMessage> messages,
        PlanGateResult gate,
        CancellationToken cancellationToken)
    {
        // Plan mode decides the route itself, from the plan's own state, so it holds for every
        // model call in a tool loop and needs no memory between calls. Planning always goes to
        // the heavy tier: the plan is the most consequential thing the fleet writes, so it is not
        // left to a triage guess. While a plan runs, each call goes to the tier the plan gave the
        // step currently in progress, so a trivial edit does not occupy the big machine in Conservative mode.
        // Aggressive mode sends unpinned plan steps to the hub.
        if (gate.Phase != PlanPhase.Off)
        {
            return await SelectPlanTargetAsync(gate, cancellationToken);
        }

        if (IsToolRoundInProgress(messages))
        {
            return ContinueToolRound();
        }

        // Deterministic, not classified: no text node can see images, so any message
        // carrying one (this turn or an earlier one still in history, e.g. a follow-up
        // question about a screenshot) always goes to a vision node. With no vision node
        // configured, PrepareMessages has already replaced the images with a note.
        if (_visionTargets.Count > 0 && messages.Any(FleetVisionImages.ContainsImage))
        {
            return await SelectVisionTargetAsync(cancellationToken);
        }

        List<FleetRouteTarget> candidates = await ChooseRepresentativesAsync(cancellationToken);
        if (candidates.Count == 1)
        {
            _activityLog.Record(candidates[0].Node.Name, "only one tier configured");
            return candidates[0];
        }

        return await RouteByTriageAsync(messages, candidates, cancellationToken);
    }

    // A tool result after the last user message. One from an earlier question says nothing about where the new one belongs.
    private static bool IsToolRoundInProgress(IReadOnlyList<ChatMessage> messages) =>
        messages.LastOrDefault(message => message.Role == ChatRole.User || message.Role == ChatRole.Tool)?.Role == ChatRole.Tool;

    // Once the latest question has a tool result, this call is a continuation of an in-progress tool round (the auto
    // function-invocation loop re-invokes this same IChatClient with the grown message list to get the final answer), not a
    // fresh user request. Re-running the triage classifier on that history breaks it: the classifier's prompt only expects a
    // plain question and has no instructions for tool-call/tool-result messages, and re-classifying here also can't recover
    // which specialist actually made the pending tool call, since this client is stateless across calls. Going straight to the
    // fallback node avoids both problems: it's the fleet's designated safe/capable node and can synthesize a final answer from
    // the tool result regardless of which node originally ran it.
    private FleetRouteTarget ContinueToolRound()
    {
        _logger.LogInformation(
            "Fleet router: continuing an in-progress tool round on {FleetNode}.",
            _fallback.Node.Name);
        _activityLog.Record(_fallback.Node.Name, "continuing tool round");
        return _fallback;
    }

    // Routes a call made in plan mode, and logs which node it went to.
    private async Task<FleetRouteTarget> SelectPlanTargetAsync(PlanGateResult gate, CancellationToken cancellationToken)
    {
        FleetRouteTarget planned = await PickForPlanAsync(gate, cancellationToken);
        _logger.LogInformation(
            "Fleet router selected {FleetNode} (plan mode, {PlanPhase}).",
            planned.Node.Name,
            gate.Phase);
        return planned;
    }

    // Routes a message that carries an image to a ready vision node, or to the first one if none is ready.
    private async Task<FleetRouteTarget> SelectVisionTargetAsync(CancellationToken cancellationToken)
    {
        FleetRouteTarget vision = await PickReadyAsync(_visionTargets, cancellationToken) ?? _visionTargets[0];
        _logger.LogInformation("Fleet router selected {FleetNode} (image attachment present).", vision.Node.Name);
        _activityLog.Record(vision.Node.Name, "image attachment");
        return vision;
    }

    // Asks the triage classifier which candidate node should take the request. If it fails, a light machine is asked instead, and
    // without an answer from there either the fallback node takes the request.
    private async Task<FleetRouteTarget> RouteByTriageAsync(
        IReadOnlyList<ChatMessage> messages,
        List<FleetRouteTarget> candidates,
        CancellationToken cancellationToken)
    {
        FleetMode mode = _modeService.Mode;
        string? route = null;
        if (_standIn?.RoutingModelJustFailed != true)
        {
            route = await AskForRouteAsync(_triageClient, "The routing model", messages, mode, candidates, cancellationToken);
            if (route is null)
            {
                _standIn?.RoutingModelFailed();
            }
        }

        if (route is null && _standIn is not null && await _standIn.PickAsync(cancellationToken) is { } machine)
        {
            route = await AskForRouteAsync(machine.Client, machine.Node.Name, messages, mode, candidates, cancellationToken);
        }

        route ??= _fallback.Node.Name;
        _logger.LogInformation("Fleet router selected {FleetNode} ({FleetMode} mode).", route, mode);
        _activityLog.Record(route, $"{mode} mode");
        return _byName[route];
    }

    // One question to a classifier: the node it picks, the fallback node when its answer names none, or null when it gave no answer.
    private async Task<string?> AskForRouteAsync(
        IChatClient classifier,
        string asked,
        IReadOnlyList<ChatMessage> messages,
        FleetMode mode,
        List<FleetRouteTarget> candidates,
        CancellationToken cancellationToken)
    {
        try
        {
            ChatResponse response = await classifier.GetResponseAsync(TriageMessages(messages), TriageOptions(mode, candidates), cancellationToken);
            return ParseRoute(
                response.Text,
                candidates.Select(candidate => candidate.Node.Name).ToHashSet(StringComparer.Ordinal),
                _fallback.Node.Name);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            _journal?.RecordError(_fallback.Node.Name, "routing", exception.Message);
            _logger.LogWarning(exception, "Fleet triage failed: {Asked} gave no answer.", asked);
            return null;
        }
    }

    // What the classifier reads: the last words of the conversation, which end with the new question. Its prompt says nothing about
    // tool calls and results, so those of earlier questions are left out.
    private static List<ChatMessage> TriageMessages(IReadOnlyList<ChatMessage> messages) =>
        [.. messages
            .Where(message => (message.Role == ChatRole.User || message.Role == ChatRole.Assistant) && !string.IsNullOrWhiteSpace(message.Text))
            .TakeLast(TriageMessageCount)
            .Select(message => new ChatMessage(message.Role, message.Text))];

    // The classifier's request: its instructions for these candidates, a short answer at no temperature, and a schema that
    // allows only the candidates' node names.
    private static ChatOptions TriageOptions(FleetMode mode, List<FleetRouteTarget> candidates) =>
        new()
        {
            Instructions = FleetRoutingPrompt.BuildInstructions(mode, NodeByTier(candidates)),
            Temperature = 0,
            MaxOutputTokens = 40,
            ResponseFormat = ChatResponseFormat.ForJsonSchema(
                FleetRoutingPrompt.BuildSchema(candidates.Select(candidate => candidate.Node.Name)),
                "route",
                "Which fleet node should handle this request")
        };

    // The node that serves each tier, for the classifier's prompt and for the tier lookup.
    private static Dictionary<string, string> NodeByTier(IEnumerable<FleetRouteTarget> targets) =>
        targets.ToDictionary(target => target.Node.Tier!, target => target.Node.Name, StringComparer.Ordinal);

    // Planning always goes to the heavy tier. Once a plan runs, chat is only a monitor: the fallback
    // node answers, while the runner sends each step to its own tier.
    private async Task<FleetRouteTarget> PickForPlanAsync(PlanGateResult gate, CancellationToken cancellationToken) =>
        gate.Phase == PlanPhase.Planning
            ? await PickForTierAsync(FleetTiers.Heavy, cancellationToken)
            : _fallback;

    private async Task<FleetRouteTarget> PickForTierAsync(string tier, CancellationToken cancellationToken)
    {
        List<FleetRouteTarget> representatives = await ChooseRepresentativesAsync(cancellationToken);
        FleetRouteTarget target = _byName[FleetRoutingPrompt.ResolveTier(tier, NodeByTier(representatives))];
        _activityLog.Record(target.Node.Name, $"plan step ({tier})");
        return target;
    }

    // One node per tier for the classifier to choose between: the first ready node in
    // each tier, or the first configured one if none is ready (its own client then
    // falls back to the fallback node).
    private async Task<List<FleetRouteTarget>> ChooseRepresentativesAsync(CancellationToken cancellationToken)
    {
        var chosen = new List<FleetRouteTarget>();
        foreach (string tier in FleetTiers.All)
        {
            List<FleetRouteTarget> group = [.. _textTargets.Where(target => target.Node.Tier == tier)];
            if (group.Count == 0)
            {
                continue;
            }

            chosen.Add(await PickReadyAsync(group, cancellationToken) ?? group[0]);
        }

        return chosen;
    }

    private async Task<FleetRouteTarget?> PickReadyAsync(
        IReadOnlyList<FleetRouteTarget> group,
        CancellationToken cancellationToken)
    {
        if (group.Count == 1)
        {
            return group[0];
        }

        foreach (FleetRouteTarget target in group)
        {
            NodeHealthSnapshot snapshot = await _healthMonitor.GetNodeAsync(target.Node.Name, cancellationToken);
            if (snapshot.Ready)
            {
                return target;
            }
        }

        return null;
    }

    /// <summary>
    /// Reads the node name from the triage answer. The JSON "node" property is preferred; a bare name is accepted too. Anything
    /// not in the allowed set returns the fallback name.
    /// </summary>
    internal static string ParseRoute(string? responseText, IReadOnlySet<string> allowed, string fallbackName)
    {
        if (!string.IsNullOrWhiteSpace(responseText))
        {
            try
            {
                using JsonDocument document = JsonDocument.Parse(responseText);
                if (document.RootElement.TryGetProperty("node", out JsonElement nodeElement) &&
                    nodeElement.ValueKind == JsonValueKind.String)
                {
                    string? fromJson = nodeElement.GetString()?.Trim();
                    if (fromJson is not null && allowed.Contains(fromJson))
                    {
                        return fromJson;
                    }
                }
            }
            catch (JsonException)
            {
                // Not valid JSON - fall through to the plain-text fallback below. This
                // should be rare given the schema-constrained ResponseFormat, but
                // keeps behavior safe if that constraint is ever relaxed or unsupported.
            }
        }

        string candidate = responseText?.Trim() ?? string.Empty;
        return allowed.Contains(candidate) ? candidate : fallbackName;
    }
}
