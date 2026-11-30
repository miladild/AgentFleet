namespace AgentFleet.Tests;

// Shared fakes for the plan runner tests.
internal static class TestDoubles
{
    // A diagram validator that says every diagram is valid.
    public static readonly IDiagramValidator Valid = new AlwaysValidDiagramValidator();

    // The output of a check command that passed.
    public static string Pass(string _) => "Exit code: 0\n--- stdout ---\nok";

    private sealed class AlwaysValidDiagramValidator : IDiagramValidator
    {
        public Task<DiagramCheck> CheckAsync(string code, CancellationToken cancellationToken) =>
            Task.FromResult(new DiagramCheck(true, true, code, null));
    }
}
