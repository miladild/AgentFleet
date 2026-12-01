namespace AgentFleet;

/// <summary>How much room a conversation may take: the token budget and the scale that turns the fleet's estimate into the model's count.</summary>
internal sealed record FitBudget(int BudgetTokens, double Scale);
