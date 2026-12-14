using Microsoft.Extensions.AI;

namespace AgentFleet;

/// <summary>Plan-mode prompt injection: which tools a request may use and which instructions or directive it starts with.</summary>
internal static class FleetPlanModeInjection
{
    /// <summary>
    /// Applies plan mode to one request. The tools are filtered by the plan phase. While planning, the planning instructions
    /// replace the agent's instructions (or are prepended when it has none), with a note for a plan file the request names.
    /// While a plan runs, the monitor directive is prepended. Otherwise the messages pass unchanged.
    /// </summary>
    // Plan-first is enforced here, in code: while there is no approved plan the model is only
    // offered read-only tools (plus propose_plan), so no prompt wording can get it to write.
    // With plan mode off nothing changes except that the plan tools are hidden.
    internal static (IReadOnlyList<ChatMessage> Messages, ChatOptions? Options) ApplyPlanMode(
        IReadOnlyList<ChatMessage> messages,
        ChatOptions? options,
        PlanGateResult gate,
        PlanModeEnvironment environment)
    {
        (IReadOnlySet<string> readOnlyTools, TestFirstMode testFirst, IReadOnlyList<FleetRouteTarget> textTargets) = environment;
        ChatOptions? filtered = PlanGate.FilterTools(options, gate.Phase, readOnlyTools);

        switch (gate.Phase)
        {
            case PlanPhase.Planning:
                string instructions = PlanGate.PlanningInstructions(gate.Plan, MachinesByTier(textTargets), testFirst);
                if (PlanFile.NamedInLatestRequest(messages) is { } named)
                {
                    instructions += "\n\n" + PlanGate.PlanFileNote(named.Path, named.Steps);
                }

                if (gate.ApprovalRefused is { } refused)
                {
                    instructions += "\n\nThe user's approval was not applied, so the plan has not started: " + refused +
                        " Tell the user this, and that they can approve the plan again once it has finished.";
                }

                if (filtered?.Instructions is null)
                {
                    return (Prepend(instructions, messages), filtered);
                }

                // Swap the agent's instructions out rather than adding to them (see PlanningInstructions).
                // Clone first: with no tools the filter hands back the caller's own options object.
                ChatOptions planning = filtered.Clone();
                planning.Instructions = instructions;
                return (messages, planning);
            case PlanPhase.Executing:
                return (Prepend(PlanGate.MonitorDirective(gate.Plan!), messages), filtered);
            default:
                return (messages, filtered);
        }
    }

    /// <summary>
    /// Lists each tier that has a machine, as "tier: machine (model)" entries joined by semicolons. The model that writes the plan
    /// reads this to know which machines it can spread steps over.
    /// </summary>
    internal static string MachinesByTier(IReadOnlyList<FleetRouteTarget> textTargets) =>
        string.Join("; ", FleetTiers.All
            .Select(tier => (Tier: tier, Nodes: textTargets.Where(target => target.Node.Tier == tier).Select(target => $"{target.Node.Name} ({target.Node.Model})").ToList()))
            .Where(entry => entry.Nodes.Count > 0)
            .Select(entry => $"{entry.Tier}: {string.Join(", ", entry.Nodes)}"));

    private static IReadOnlyList<ChatMessage> Prepend(string directive, IReadOnlyList<ChatMessage> messages) =>
        [new(ChatRole.System, directive), .. messages];
}
