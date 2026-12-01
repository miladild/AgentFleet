namespace AgentFleet;

// The step a scratch check verifies and the machine it runs on: passed together to every workspace manager.
internal sealed record ScratchCheckTarget(PlanRecord Plan, PlanStep Step, string Machine);
