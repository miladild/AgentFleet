namespace AgentFleet;

/// <summary>Runs a step's check, its repair command and its frozen tests through the command runner.</summary>
internal sealed class PlanStepRunner
{
    private readonly Func<string, string?, CancellationToken, Task<string>> _runCommand;

    /// <summary>Creates the step runner over the command runner that runs a command line in a folder.</summary>
    public PlanStepRunner(Func<string, string?, CancellationToken, Task<string>> runCommand)
    {
        _runCommand = runCommand;
    }

    /// <summary>
    /// Runs a step's own check. A plain node test command runs first with the runner forced to exit: when that run fails, its
    /// output is the check's result and the original command is not run, so a test that leaves a handle open does not cost the
    /// full timeout in every round. When the forced run passes, the original command runs as before, so a hang in it still
    /// fails the check by timeout. When the forced run crashed at node's exit on Windows (see ForcedExitCrash.ForcedExitCrashed), it says
    /// nothing about the tests, so the original command runs and its result is the check's. Any other command runs once, as it is.
    /// When <paramref name="bounded"/> is set (the check hung in an earlier round) a plain node test command runs with a short
    /// per-test limit instead; the command stored in the plan is not changed.
    /// </summary>
    internal async Task<string> RunStepCheckAsync(PlanRecord plan, string command, CancellationToken cancellationToken, bool bounded = false)
    {
        if (bounded && ForcedExitCrash.BoundedCommand(command) is { } limited)
        {
            command = limited;
        }

        if (ForcedExitCrash.ForcedExitCommand(command, ForcedExitCrash.FirstRunForcedExitFlags) is { } forced)
        {
            string forcedResult = await _runCommand(forced, plan.WorkingDirectory, cancellationToken);
            if (!forcedResult.StartsWith("Exit code: 0", StringComparison.Ordinal) && !ForcedExitCrash.ForcedExitCrashed(forcedResult))
            {
                return forcedResult;
            }
        }

        // The command as written has no force-exit flag, so a test that leaves a handle open could keep it alive: it carries the preload that names the handle.
        return await _runCommand(OpenHandlePreload.WithPreload(command) ?? command, plan.WorkingDirectory, cancellationToken);
    }

    /// <summary>
    /// Runs one of the environment doctor's commands (EnvironmentDoctor) the way a check runs: in the plan's folder, on
    /// the machine the current worker scope selects, as the same limited account, and under the same policy. The
    /// command comes from the doctor's own list, never from a model.
    /// </summary>
    internal async Task<(bool Succeeded, string Output)> RunRepairCommandAsync(PlanRecord plan, string command, CancellationToken cancellationToken)
    {
        if (PlanRunnerToolPolicy.CommandRefusal(command) is { } refusal)
        {
            return (false, refusal);
        }

        string result = await _runCommand(command, plan.WorkingDirectory, cancellationToken);
        return (result.StartsWith("Exit code: 0", StringComparison.Ordinal), PlanCheckOutput.Shorten(FailureLocation.ProjectRelative(result, plan.WorkingDirectory)));
    }

    /// <summary>
    /// Runs a frozen test set's command the way a check runs, on the machine the current worker scope selects, and returns the
    /// whole output (not shortened) so the caller can tell that no test ran. A refused command returns the refusal as its output.
    /// </summary>
    internal async Task<string> RunFrozenTestsAsync(PlanRecord plan, string command, CancellationToken cancellationToken)
    {
        if (PlanRunnerToolPolicy.CommandRefusal(command) is { } refusal)
        {
            return refusal;
        }

        return FailureLocation.ProjectRelative(await _runCommand(command, plan.WorkingDirectory, cancellationToken), plan.WorkingDirectory);
    }
}
