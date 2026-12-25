namespace AgentFleet;

/// <summary>
/// The run store plus the frozen tests of a plan: the accepted bytes of each frozen file and the set recorded per step. What
/// freezing and checking a step's tests needs.
/// </summary>
internal interface IFrozenTestRunStore : IPlanRunStore
{
    /// <summary>Saves the accepted bytes of a frozen test file and returns their SHA-256 name in upper case hex.</summary>
    string SaveFrozenContent(string planId, byte[] bytes);

    /// <summary>Reads the accepted bytes of a frozen test file by their SHA-256 name, or null when they are not stored.</summary>
    byte[]? ReadFrozenContent(string planId, string sha256);

    /// <summary>Records the frozen test set of a step on the plan and returns the plan, or null when there is no such plan.</summary>
    PlanRecord? AddFrozenTests(string id, PlanFrozenTestSet set);

    /// <summary>Opens the fixed tests of a tests step again, and gives that step and the step that could not pass them a fresh start.</summary>
    void ReopenTests(string id, int testsStepId, int stepId, string whatIsWrong);
}
