namespace AgentFleet;

/// <summary>What a test run's output says went wrong before any test ran: no test files were found, or the tests could not be collected.</summary>
internal sealed record TestRunProblems(bool NoTestFiles, bool CollectionFailed);
