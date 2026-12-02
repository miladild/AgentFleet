namespace AgentFleet;

/// <summary>What the ruler is shown about one disputed test: the plan, the step, the test and output texts, and who wrote the test.</summary>
/// <param name="Plan">The plan that holds the step.</param>
/// <param name="Step">The step whose check failed on the disputed test.</param>
/// <param name="Files">The frozen test files that hold the failing tests, and the files the step changed.</param>
/// <param name="Evidence">The check's output and the dispute reason.</param>
/// <param name="OwnTest">True when the step wrote the disputed tests itself rather than an earlier step.</param>
internal sealed record TestRulingParts(
    PlanRecord Plan,
    PlanStep Step,
    TestRulingFiles Files,
    TestRulingEvidence Evidence,
    bool OwnTest = false);
