namespace AgentFleet;

/// <summary>
/// The run store plus the frozen tests of a plan: the accepted bytes of each frozen file, the set recorded per step, and the
/// amendment of one file after a ruling. What freezing, checking and ruling on a step's tests needs.
/// </summary>
internal interface IFrozenTestRunStore : IPlanRunStore
{
    /// <summary>Saves the accepted bytes of a frozen test file and returns their SHA-256 name in upper case hex.</summary>
    string SaveFrozenContent(string planId, byte[] bytes);

    /// <summary>Reads the accepted bytes of a frozen test file by their SHA-256 name, or null when they are not stored.</summary>
    byte[]? ReadFrozenContent(string planId, string sha256);

    /// <summary>Records the frozen test set of a step on the plan and returns the plan, or null when there is no such plan.</summary>
    PlanRecord? AddFrozenTests(string id, PlanFrozenTestSet set);

    /// <summary>Replaces the accepted hash of one frozen file after a ruling and returns the new hash, or null when nothing was amended.</summary>
    string? AmendFrozenFile(string id, int stepId, string path, string newSha256);
}
