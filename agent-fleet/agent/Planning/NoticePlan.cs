namespace AgentFleet;

/// <summary>The plan a notice is about: its id and title, and how many of its steps are done, parked and in all.</summary>
internal sealed record NoticePlan(string PlanId, string PlanTitle, int StepsDone, int StepsParked, int StepsTotal);
