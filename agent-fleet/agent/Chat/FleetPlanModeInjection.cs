using Microsoft.Extensions.AI;

namespace AgentFleet;

/// <summary>Plan-mode prompt injection: which tools a request may use and which instructions or directive it starts with.</summary>
internal static class FleetPlanModeInjection
{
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

    // "heavy: hub (qwen3-coder:30b); standard: worker1 (qwen2.5-coder:7b)": what the planner can spread steps over.
    internal static string MachinesByTier(IReadOnlyList<FleetRouteTarget> textTargets) =>
        string.Join("; ", FleetTiers.All
            .Select(tier => (Tier: tier, Nodes: textTargets.Where(target => target.Node.Tier == tier).Select(target => $"{target.Node.Name} ({target.Node.Model})").ToList()))
            .Where(entry => entry.Nodes.Count > 0)
            .Select(entry => $"{entry.Tier}: {string.Join(", ", entry.Nodes)}"));

    private static IReadOnlyList<ChatMessage> Prepend(string directive, IReadOnlyList<ChatMessage> messages) =>
        new List<ChatMessage> { new(ChatRole.System, directive) }.Concat(messages).ToList();
}
