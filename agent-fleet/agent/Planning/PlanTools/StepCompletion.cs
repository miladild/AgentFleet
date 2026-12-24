namespace AgentFleet;

/// <summary>The reply to a step completion attempt: whether the step is done, the message for the model, and the check's details.</summary>
/// <param name="Done">True when the step's check passed or the step was already done; false when the reply refuses or fails the step.</param>
/// <param name="Message">The reply text the model reads.</param>
/// <param name="Output">The check's output, shown to the model when the check failed.</param>
/// <param name="Restored">Files the fleet put back from git because the step deleted them and no step names them.</param>
/// <param name="ExitCode">The exit code the step's check reported, when it ran and reported one; null otherwise.</param>
/// <param name="Tests">The tests the check's whole output named, when the check failed and named any.</param>
internal sealed record StepCompletion(bool Done, string Message, string? Output = null, string? Restored = null, int? ExitCode = null,
    TestRunNames? Tests = null);
