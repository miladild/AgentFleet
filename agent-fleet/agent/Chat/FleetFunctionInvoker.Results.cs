using Microsoft.Extensions.AI;

namespace AgentFleet;

/// <summary>
/// What happens to a call's result once it has run: the notes the result gets, the flags that end the turn, and the
/// repair round's count. The notes go in the tool's result, never as messages of their own.
/// </summary>
internal sealed partial class FleetFunctionInvoker
{
    // A run with the preload that ended because something stayed open after its tests is explained once: the stuck-step guard's own
    // note follows from the second one, and says the rest.
    private static object? ExplainOpenHandle(
        FunctionInvocationContext context, string toolName, bool fromRunner, object? result, CommandRunOutcome run)
    {
        if (fromRunner && toolName == "run_command" && OpenHandlePreload.IsLoadedBy(ArgumentText(context.Arguments, "command")) &&
            result?.ToString() is { } openText && (!run.WatchedForStuck || run.Stuck.Repeats <= 1) &&
            OutcomeClassifier.OfRunnerResult(PlanCheckOutput.ExitCodeOf(openText), run.Killed, openText) == OutcomeClass.OpenHandle)
        {
            return $"{openText}\n\n[HARNESS] {OpenHandlePreload.Explanation(OpenHandlePreload.ResourceFrom(openText))}";
        }

        return result;
    }

    // A test run in a plan step's folder: the files it created that the plan does not name are removed, and the result says which.
    private async Task<object?> RemoveTestRunLeftoversAsync(
        (string Folder, IReadOnlyList<string>? Before, IReadOnlyList<string> Planned) started, object? result, CancellationToken cancellationToken)
    {
        LeftoverRemoval removal = await plan.PlanTools.Leftovers.RemoveTestRunLeftoversAsync(started.Folder, started.Before, started.Planned, cancellationToken);
        if (removal.Skipped is { } skippedReason)
        {
            toolLoopLogger.LogWarning("A worker's test run left files that were not removed: {Reason}", skippedReason);
        }

        if (removal.Removed.Count > 0)
        {
            result = $"{result}\n\n[HARNESS] The test run created files the plan does not name, and they were removed: " +
                     $"{string.Join(", ", removal.Removed.Take(10))}{(removal.Removed.Count > 10 ? $", and {removal.Removed.Count - 10} more" : string.Empty)}.";
        }

        return result;
    }

    // The same command run again and again with no file changed in between: the third result says so, and the fifth ends the turn.
    private static object? ApplyRepeatedRunWatch(FunctionInvocationContext context, string toolName, object? result)
    {
        if (ActivityOf(context)?.RepeatedRuns is not { } watch)
        {
            return result;
        }

        string? command = toolName == "run_command" ? ArgumentText(context.Arguments, "command") : null;
        RepeatedRunDecision decision = watch.Observe(toolName, command, !ToolLoopGuard.IsError(result?.ToString() ?? string.Empty));
        if (decision.Action == RepeatedRunAction.None)
        {
            return result;
        }

        if (decision.Action == RepeatedRunAction.Stop)
        {
            context.Terminate = true;
        }

        return $"{result}\n\n[Fleet repeated-run guard] {decision.Note}";
    }

    // The same failing tests coming back after edits: the run before the limit says so, and the run at the limit ends the turn and
    // marks the round, so the next round starts a new conversation. A test run passes its printed result and whether the runner
    // killed it; any other call passes null, and only an edit among those counts.
    private static object? ApplyEditLoopWatch(FunctionInvocationContext context, string toolName, object? result, (string Text, bool Killed)? testRun)
    {
        if (ActivityOf(context) is not { EditLoop: { } watch } activity)
        {
            return result;
        }

        OutcomeClass? outcome = testRun is { } ran
            ? OutcomeClassifier.OfRunnerResult(PlanCheckOutput.ExitCodeOf(ran.Text), ran.Killed, ran.Text)
            : null;
        EditLoopDecision decision = watch.Observe(toolName, !ToolLoopGuard.IsError(result?.ToString() ?? string.Empty), outcome, testRun?.Text);
        if (decision.Action == EditLoopAction.None)
        {
            return result;
        }

        if (decision.Action == EditLoopAction.Stop)
        {
            activity.EditLoopNames = decision.Names;
            activity.EndedForEditLoop = true;
            context.Terminate = true;
        }

        return $"{result}\n\n[Fleet edit-loop guard] {decision.Note}";
    }

    // The runner's result is shaped here: the loop guard's note and the stuck-step note (a stop ends the turn).
    private object? ApplyRunnerGuards(FunctionInvocationContext context, object? result, StuckDecision stuck)
    {
        result = ToolLoopGuard.Apply(context, result, toolLoopLogger);
        if (stuck.Action != StuckAction.None)
        {
            // The note goes in the tool's result, like the loop guard's. A stop ends the turn, so the runner checks the step.
            result = $"{result}\n\n[Fleet stuck-step guard] {stuck.Note}";
            if (stuck.Action == StuckAction.Stop)
            {
                context.Terminate = true;
            }
        }

        return result;
    }

    // The calls that end the turn: a saved plan, a proposed check, the last round of the attempt, and an edit check that has stopped.
    // These only set the flag; the result does not change.
    private void EndTurnIfNeeded(FunctionInvocationContext context, string toolName, bool fromRunner, object? result)
    {
        // A saved plan ends the turn. The model that writes the plan has nothing left to do, but it has been seen proposing again and
        // again in one reply, and each proposal replaces the last, so a later, worse version won (measured: six
        // proposals in one turn, the last a one-step plan). The plan itself is the answer the user sees.
        if (toolName == "propose_plan" && result?.ToString()?.StartsWith("Plan saved", StringComparison.Ordinal) == true)
        {
            context.Terminate = true;
        }

        // A proposal is the auditor's whole answer: the runner reads it from the reply, so the turn ends here.
        if (fromRunner && toolName == "propose_check")
        {
            context.Terminate = true;
        }

        // Iteration counts from 0: this ends the attempt after plan.CurrentStepToolRounds rounds of tool calls.
        if (fromRunner && context.Iteration >= plan.CurrentStepToolRounds - 1)
        {
            context.Terminate = true;
        }

        // The edit check ends the round when the project has stopped improving, or when every check passes.
        if (fromRunner && EditCheckContext.Current is { StopRequested: true })
        {
            context.Terminate = true;
        }
    }

    // The counter of a round whose reads are limited when the read budget is on, or null.
    private StepToolActivity? ReadLimitedRound(FunctionInvocationContext context) =>
        (harness ?? DefaultHarness).EnableBudgetFilter &&
        RunnerCallContext.Activity(context.Options) is { LimitsReads: true } round
            ? round
            : null;

    // A repair round already holds the step's files, and a model that is asked a second time has read them, so reading on is not work: after a few reads in a row the result says
    // to write, and after a few more the round ends. The note goes in the tool's result, never as a message of its own, so
    // the turns stay in the order the model's chat template expects.
    private object? ApplyReadBudget(FunctionInvocationContext context, string toolName, object? result)
    {
        if (ReadLimitedRound(context) is not { } round)
            return result;

        HarnessOptions limits = harness ?? DefaultHarness;
        // Only a write to the step's own files starts the count again: a model that writes scratch scripts to try things is still looking.
        bool worked = !ToolLoopGuard.IsError(result?.ToString() ?? string.Empty) &&
            (!StepToolActivity.IsEdit(toolName) || plan.PlanTools.Scopes.RunningStepScope(context.Messages) is not { } scope ||
             FileGuard.WritesDeclaredFile(toolName, context.Arguments, scope.WorkingDirectory, scope.DeclaredPaths));
        int reads = round.CountRead(toolName, worked);
        if (reads >= limits.EndAfterReads)
        {
            result = $"{result}\n\n[HARNESS] You have made {reads} consecutive read calls without an edit. This round ends now.";
            round.EndedForReads = true;
            context.Terminate = true;
        }
        else if (reads >= limits.NudgeAfterReads)
        {
            result = $"{result}\n\n[HARNESS] You have made {reads} consecutive read calls. Your next call MUST be edit_file, write_file, or report_blocker.";
        }

        if (round.RepairRound && round.ToolCalls >= limits.MaxCallsRepair)
        {
            context.Terminate = true;
        }

        return result;
    }

    // The model is told how many rounds are left in the last few, so it can leave the project in a working state.
    private object? AddRoundsLeftNote(FunctionInvocationContext context, bool fromRunner, object? result)
    {
        int roundsLeft = plan.CurrentStepToolRounds - (context.Iteration + 1);
        if (fromRunner && roundsLeft is >= 1 and <= ToolLoopGuard.RoundBudgetWarnAt)
        {
            result = ToolLoopGuard.WithRoundBudget(result, roundsLeft);
        }

        return result;
    }
}
