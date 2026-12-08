namespace AgentFleet;

/// <summary>Makes the edit check of a worker attempt and writes down how it finished.</summary>
internal sealed class EditCheckSetup
{
    private readonly PlanStepRunner _commands;
    private readonly ILogger _logger;
    private readonly PlanRunnerOptions _options;
    private readonly TypecheckAdvisor _typecheck;

    /// <summary>Makes the setup of an attempt from the collaborators the attempts share.</summary>
    public EditCheckSetup(PlanStepRunner commands, ILogger logger, PlanRunnerOptions options, TypecheckAdvisor typecheck)
    {
        _commands = commands;
        _logger = logger;
        _options = options;
        _typecheck = typecheck;
    }

    /// <summary>
    /// The edit check runs the step's own check after each edit a worker model makes (see EditCheckGate). It needs a worker whose
    /// files it can read and write as bytes, and a step with a check that may run. The test-first tests step writes tests that are allowed to
    /// fail while they are written, so it is never checked this way.
    /// </summary>
    public EditCheckGate? Create(PlanRecord plan, PlanStep step, IWorkerWorkspaceSession worker)
    {
        if (!_options.EditCheck.Enabled || _options.IsTestFirstTestsStep(step) || string.IsNullOrWhiteSpace(step.Verify) ||
            PlanRunnerToolPolicy.CommandRefusal(step.Verify) is not null || worker is not IEditCheckFiles files)
        {
            return null;
        }

        string command = step.Verify!;
        return new EditCheckGate(files, cancellationToken => _commands.RunFrozenTestsAsync(plan, command, cancellationToken),
            output => RoundScore.Of(PlanFailure.FailureSignature(output), output),
            _typecheck.RenameDue(plan, step) ?_options.EditCheck.ForARename() : _options.EditCheck,
            line => _logger.LogInformation("Plan {PlanId} step {StepId}: edit check: {Line}", plan.Id, step.Id, line));
    }

    /// <summary>Finishes the gate and returns the summary for the attempt's event, or null when no gate was made.</summary>
    public async Task<string?> FinishAsync(EditCheckGate? gate, PlanRecord plan, PlanStep step, int attempt)
    {
        if (gate is null) return null;
        EditCheckSummary summary = await gate.FinishAsync(CancellationToken.None);
        string text = summary.Describe();
        _logger.LogInformation("Plan {PlanId} step {StepId} attempt {Attempt}: edit check finished: {Summary}", plan.Id, step.Id, attempt, text);
        return $"Edit check: {text}";
    }
}
