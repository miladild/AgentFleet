namespace AgentFleet;

/// <summary>
/// The round budget: the countdown line that a plan step's tool results carry as the round cap approaches.
/// </summary>
internal static partial class ToolLoopGuard
{
    /// <summary>A plan step's tool result carries the rounds left once this many or fewer remain before the round cap.</summary>
    public const int RoundBudgetWarnAt = 5;

    /// <summary>The opening text of the round budget line. The repeat check finds the line by it and leaves it out.</summary>
    internal const string RoundBudgetPrefix = "[Round budget:";

    /// <summary>Builds the round budget line that tells the model how many tool calls are left in this round.</summary>
    public static string RoundBudgetLine(int roundsLeft) =>
        $"{RoundBudgetPrefix} {roundsLeft} tool calls left in this round. Leave the project in a state that works, and say what you would do next.]";

    /// <summary>Adds the round budget line to a tool result. The line is left out of the repeat check, so the countdown is not a change.</summary>
    public static string WithRoundBudget(object? result, int roundsLeft)
    {
        string text = result?.ToString() ?? string.Empty;
        return text.Length == 0 ? RoundBudgetLine(roundsLeft) : text + "\n\n" + RoundBudgetLine(roundsLeft);
    }
}
