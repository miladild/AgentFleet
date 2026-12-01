namespace AgentFleet.Tests;

// Plan steps for the tests that build a plan around one or two plain steps.
internal static class TestSteps
{
    // A step that changes one file and is checked with the given command.
    public static PlanStepInput Named(string title, string file, string? verify = "check") =>
        new(title, "detail", [file], verify, "standard");
}
