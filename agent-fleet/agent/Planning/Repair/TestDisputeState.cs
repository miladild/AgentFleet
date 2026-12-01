namespace AgentFleet;

/// <summary>
/// The facts about a step that decide whether a dispute of a frozen test is ruled on (see TestDispute.Evaluate).
/// </summary>
/// <param name="TestFirstOn">Whether the test-first setting is on.</param>
/// <param name="OrdinaryStep">Whether the step is an ordinary one, not the tests step itself.</param>
/// <param name="HasFrozenFiles">Whether the plan has frozen test files.</param>
/// <param name="Disputed">Whether the model disputed a test in this attempt.</param>
/// <param name="RulingsMade">How many rulings the step already had.</param>
/// <param name="UnresolvedAsks">How many ruler calls ended in no usable answer or a refused correction.</param>
internal sealed record TestDisputeState(
    bool TestFirstOn,
    bool OrdinaryStep,
    bool HasFrozenFiles,
    bool Disputed,
    int RulingsMade,
    int UnresolvedAsks);
