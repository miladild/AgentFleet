using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// A step's own check runs only the tests of the files it touched, so a step can pass while it breaks an older test that a later
/// step would have caught at the end of the plan. When a step's check passes, the plan's whole-project check (the last step's
/// Verify) runs in the same workspace, before the step's changes are synced back. If it fails, the worker gets one more round in
/// the same conversation, once per attempt, so the break is fixed where it happened. A step that broke a check that was green after
/// the step before it gets two such rounds and is not accepted while the check still fails.
/// </summary>
internal sealed partial class StepAcceptance
{
    /// <summary>The run-log kind of the one extra round a passing step is given when the whole-project check fails.</summary>
    private const string FinalCheckRoundKind = "final-check-round";

    /// <summary>The run-log kind of a whole-project check moved from a worker that cannot run it to the hub's copy.</summary>
    private const string FinalCheckMovedKind = "final-check-moved";

    /// <summary>The run-log kind of a whole-project check that could not run anywhere, so it did not hold the step.</summary>
    private const string FinalCheckUnavailableKind = "final-check-unavailable";

    /// <summary>How many failing test names the run log names.</summary>
    internal const int FinalCheckNamesShown = 5;

    /// <summary>How much of a check's output the moved and unavailable events keep.</summary>
    internal const int FinalCheckDetailCharacters = 400;

    // The shell's word for a program it cannot find: 127 from sh and bash, 9009 from cmd, and cmd's own sentence.
    [GeneratedRegex(@"\AExit code: (?:127|9009)\b|is not recognized as an internal or external command")]
    private static partial Regex MissingCommand();

    /// <summary>Whether a command's output says its program could not be found, as opposed to a check that ran and failed.</summary>
    internal static bool CommandMissing(string output) => MissingCommand().IsMatch(output);

    /// <summary>
    /// A failing whole-project check: the command, its trimmed output, the failing item names the output printed, and the files this
    /// step lists that the output names (relative paths).
    /// </summary>
    internal sealed record FinalCheckFailure(string Command, string Output, IReadOnlyList<string> FailingItems, IReadOnlyList<string> OwnFiles);

    // A path-like token with a source or test extension, as a check prints it (for example "test/old.test.ts:12:3").
    [GeneratedRegex(@"(?<![\w./\\-])[\w./\\-]+\.(?:cjs|cs|cts|c|cpp|go|h|java|jsx|js|kt|mjs|mts|php|py|rb|rs|tsx|ts)(?![\w-])", RegexOptions.IgnoreCase)]
    private static partial Regex SourcePathToken();

    /// <summary>
    /// Runs the plan's whole-project check after a step's own check passed and before its changes are synced back. Returns the
    /// failure, or null when the check passed or did not run. It does not run when the rule does not apply: the tests step of
    /// test-first mode, the last step itself, a plan of one step, a last step without a usable Verify, a last step whose Verify
    /// is this step's, and a plan without a project folder. A failure that names a file a later step lists is expected until that
    /// step is written, so it is not a failure here, unless it also names a file this step lists: that one is this step's own. A command that cannot run (a timeout, a worker that cannot be reached) is
    /// logged and treated as a pass: the check must never fail a step by itself. A command whose program is missing on the worker
    /// (measured: "tsc: not found" on one worker, so a step that broke an old test was taken and the plan blocked at its last step)
    /// runs again on the hub's copy, which holds the step's changes; missing there too, it is logged and treated as a pass.
    /// </summary>
    internal async Task<FinalCheckFailure?> RunFinalCheckAsync(FinalCheckInput input, CancellationToken cancellationToken)
    {
        PlanRecord plan = input.Round.Site.Plan;
        PlanStep step = input.Round.Site.Step;
        if (!FinalCheckRuleApplies(plan, step, input.IsFinalValidation))
        {
            return null;
        }

        StepEventScope at = input.Round.Scope;
        string command = plan.Steps.MaxBy(candidate => candidate.Id)!.Verify!;
        try
        {
            (bool passed, string output) = await RunWholeProjectCheckAsync(at, plan, command, cancellationToken);
            if (!passed && CommandMissing(output))
            {
                _events.Record(at, FinalCheckUnavailableKind,
                    $"`{command}` cannot run, so the whole project was not checked after this step: {RunText.Cut(output, FinalCheckDetailCharacters)}");
                return null;
            }

            if (passed)
            {
                _outcomes.NoteRun(plan.Id, step.Id, true);
                return null;
            }

            _outcomes.NoteRun(plan.Id, step.Id, false);
            return FailureOf(plan, step, command, output);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogWarning(exception, "Plan {PlanId} step {StepId}: the whole-project check could not run, so it does not hold the step.", plan.Id, step.Id);
            return null;
        }
    }

    private static FinalCheckFailure? FailureOf(PlanRecord plan, PlanStep step, string command, string output)
    {
        (IReadOnlyList<string> ownFiles, bool namesLaterFile) = NamedFiles(plan, step, output);
        if (ownFiles.Count == 0 && namesLaterFile)
        {
            return null;
        }

        return new FinalCheckFailure(command, output, PlanFailure.FailureSignature(output).Items, ownFiles);
    }

    private async Task<(bool Passed, string Output)> RunWholeProjectCheckAsync(StepEventScope at, PlanRecord plan, string command,
        CancellationToken cancellationToken)
    {
        (bool passed, string output) = await _tools.Commands.RunRepairCommandAsync(plan, command, cancellationToken);
        if (passed || !CommandMissing(output) || WorkerWorkspaceContext.Current is not { } worker)
        {
            return (passed, output);
        }

        _events.Record(at, FinalCheckMovedKind,
            $"`{command}` cannot run on {worker.Machine}, so it runs on the hub's copy of the project: {RunText.Cut(output, FinalCheckDetailCharacters)}");
        using (WorkerWorkspaceContext.Suspend())
        {
            return await _tools.Commands.RunRepairCommandAsync(plan, command, cancellationToken);
        }
    }

    private bool FinalCheckRuleApplies(PlanRecord plan, PlanStep step, bool isFinalValidation)
    {
        if (_options.IsTestFirstTestsStep(step) || isFinalValidation || plan.Steps.Count < 2 || string.IsNullOrWhiteSpace(plan.WorkingDirectory))
        {
            return false;
        }

        PlanStep last = plan.Steps.MaxBy(candidate => candidate.Id)!;
        return !_options.IsTestFirstTestsStep(last) && !string.IsNullOrWhiteSpace(last.Verify) && last.Verify != step.Verify &&
            PlanRunnerToolPolicy.CommandRefusal(last.Verify) is null;
    }

    /// <summary>
    /// The source and test files a failure output names, sorted into the files this step lists (Own, relative paths) and whether it
    /// also names a file only a step after this one lists. The names are compared with the declared paths the same way the runner
    /// compares any name with a declared path. A file both this step and a later step list is this step's: the step wrote it, so a
    /// failure in it is the step's to fix now (measured: a step was accepted with a type error standing in its own file because
    /// a later step listed the file too, and the error hid the real fault of the next step).
    /// </summary>
    private static (IReadOnlyList<string> Own, bool NamesLater) NamedFiles(PlanRecord plan, PlanStep step, string output)
    {
        string[] own = [.. FleetPlanContext.DeclaredPaths(plan, step)];
        string[] later = [.. plan.Steps.Where(candidate => candidate.Id > step.Id).SelectMany(candidate => FleetPlanContext.DeclaredPaths(plan, candidate))];
        var ownNamed = new List<string>();
        bool namesLater = false;
        foreach (Match token in SourcePathToken().Matches(output))
        {
            string full;
            try
            {
                full = Path.GetFullPath(Path.Combine(plan.WorkingDirectory!, token.Value));
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
            {
                continue;
            }

            if (own.Any(declared => FleetPlanContext.Names(declared, full)))
            {
                string relative = Path.GetRelativePath(plan.WorkingDirectory!, full).Replace('\\', '/');
                if (!ownNamed.Contains(relative, StringComparer.OrdinalIgnoreCase))
                {
                    ownNamed.Add(relative);
                }
            }
            else if (later.Any(declared => FleetPlanContext.Names(declared, full)))
            {
                namesLater = true;
            }
        }

        return (ownNamed, namesLater);
    }

    /// <summary>
    /// How many extra rounds a passing step gets in one attempt when the whole-project check fails and the step broke it: the
    /// check was green after the last earlier step and is red now. A failure that was already there before the step (the
    /// project was red after an earlier step, or no earlier step ran the check, so there is nothing to compare with) gets one.
    /// </summary>
    internal const int FinalCheckRegressionRounds = 2;

    // The whole-project check outcome of each accepted step of each plan in this process. The latest accepted outcome among the
    // steps a step depends on is the baseline for that step. It is kept in memory, not in the run log, so the run log is unchanged;
    // after a restart there is no baseline and a failure is treated as already there.
    private readonly FinalCheckOutcomes _outcomes = new();

    /// <summary>The step was accepted: what its whole-project check showed becomes the baseline for the steps that depend on it.</summary>
    internal void CommitFinalCheckOutcome(string planId, int stepId) => _outcomes.Accept(planId, stepId);

    /// <summary>
    /// A step starts again (a first run, the user's retry, a fresh attempt group): what it recorded in an earlier run is dropped,
    /// so a stale outcome is never a baseline and its removed-file list starts empty.
    /// </summary>
    internal void BeginStep(string planId, int stepId)
    {
        _outcomes.ForgetStep(planId, stepId);
        _leftoversRemoved.ForgetStep(planId, stepId);
    }

    /// <summary>A plan is over: everything this class remembers about it is dropped.</summary>
    internal void ForgetPlan(string planId)
    {
        _outcomes.ForgetPlan(planId);
        _leftoversRemoved.ForgetPlan(planId);
    }

    /// <summary>The run-log kind of a step sent back for good because the whole-project check still fails after its extra rounds.</summary>
    private const string FinalCheckSentBackKind = "final-check-sent-back";

    /// <summary>
    /// The extra rounds a passing step gets when the whole-project check failed, once per attempt: one, or two when the step broke a
    /// check that was green after the last earlier step (see FinalCheckRegressionRounds). After the last extra round a step that
    /// broke the check is not accepted: the round counts as failed on the repair ladder and the step is sent back with the
    /// failure, until the check is green again. A failure that was there before the step is accepted after its one round, as
    /// before. It applies only when the step would otherwise be accepted: a step another rule already sent back in this round is
    /// not given this message, and the rule applies on its next passing check. Returns the completion with the round's message, or
    /// the completion unchanged. ChargedSendBack: that round counts against the rung.
    /// </summary>
    private (StepCompletion Result, bool ChargedSendBack) WithFinalCheckRound(LadderRound round, StepCompletion result, FinalCheckFailure failure)
    {
        PlanRecord plan = round.Site.Plan;
        PlanStep step = round.Site.Step;
        if (!result.Done)
        {
            return (result, false);
        }

        bool brokeIt = FinalCheckWasGreenBefore(plan, step);
        int given = FinalCheckRoundsGiven(plan, step, round.Site.Attempt);
        string named = failure.FailingItems.Count == 0
            ? "no failing test name was printed"
            : $"first failing: {string.Join(", ", failure.FailingItems.Take(FinalCheckNamesShown))}";
        if (given >= (brokeIt ? FinalCheckRegressionRounds : 1))
        {
            if (!brokeIt)
            {
                return (result, false);
            }

            string refusal = FinalCheckSentBackMessage(failure);
            _events.Record(round.Scope, FinalCheckSentBackKind,
                $"`{failure.Command}` still fails on the whole project after {given} extra rounds ({named}), and it was green before this step. The step is not accepted.");
            return (new StepCompletion(false, refusal, refusal, result.Restored), true);
        }

        _events.Record(round.Scope, FinalCheckRoundKind,
            $"`{failure.Command}` fails on the whole project after this step's check passed ({named}). " +
            "The worker gets one more round before the step is accepted.");
        string note = FinalCheckRoundMessage(failure);
        return (new StepCompletion(false, note, note, result.Restored), false);
    }

    // How many extra whole-project rounds the step was given in this attempt since its last fresh start.
    private int FinalCheckRoundsGiven(PlanRecord plan, PlanStep step, int attempt) =>
        _store.StepEventsSinceRetry(plan.Id, step.Id).Count(runEvent => runEvent.Kind == FinalCheckRoundKind && runEvent.Attempt == attempt);

    // Whether the whole-project check was green where this step started: the latest accepted outcome among the steps it depends on
    // is a pass. With no such outcome (the first checked step, a step whose predecessors were not checked, or the runner restarted)
    // or a red one there is no green baseline, so the failure may have been there before this step started.
    private bool FinalCheckWasGreenBefore(PlanRecord plan, PlanStep step) => _outcomes.BaselineFor(plan, step) == true;

    private static string FinalCheckSentBackMessage(FinalCheckFailure failure)
    {
        string files = string.Join(", ", SourcePathToken().Matches(failure.Output).Select(match => match.Value).Distinct().Take(FinalCheckNamesShown));
        string broke = failure.FailingItems.Count == 0 && files.Length == 0
            ? "The output printed no test name or file."
            : $"It breaks {(failure.FailingItems.Count == 0 ? string.Empty : $"the test{(failure.FailingItems.Count == 1 ? string.Empty : "s")} {string.Join(", ", failure.FailingItems.Take(FinalCheckNamesShown).Select(item => $"\"{item}\""))}")}" +
              $"{(files.Length == 0 ? string.Empty : $"{(failure.FailingItems.Count == 0 ? string.Empty : " in ")}{files}")}.";
        return $"The project's final check (`{failure.Command}`) passed before this step and fails now, even after the extra rounds you were given. {broke} " +
               "This step is not accepted until the whole-project check is green again. Fix what broke it, in whichever file the failure is, and do not change " +
               "the tests that were passing before unless the step's text says to. Output:\n" + failure.Output;
    }

    private static string FinalCheckRoundMessage(FinalCheckFailure failure)
    {
        string own = failure.OwnFiles.Count == 0
            ? string.Empty
            : $" The output names {string.Join(", ", failure.OwnFiles.Select(file => $"`{file}`"))}, which this step lists, so the fault is in this step's own work: fix it there.";
        return $"The check for this step passed, but the project's final check (`{failure.Command}`) fails now. It runs the whole project, " +
               $"so a change in this step or in an earlier one probably broke something that already worked.{own} Find what broke it and fix it " +
               "there, even in a file this step does not list: a call whose arguments or name changed in an earlier step is a common cause. " +
               "Do not change the tests that were passing before unless the step's text says to. Output:\n" + failure.Output;
    }
}
