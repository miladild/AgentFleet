using Microsoft.Extensions.AI;

namespace AgentFleet;

/// <summary>
/// The checks before a call runs and the run itself, in the order InvokeCoreAsync runs them. A check that refuses returns the
/// result the call ends with, and the caller returns it at once.
/// </summary>
internal sealed partial class FleetFunctionInvoker
{
    // A runner request: the arguments it names are recorded for the step's counter, and the tool policy may refuse it, which ends the turn.
    private (object? Result, string Outcome)? CheckRunnerRequest(FunctionInvocationContext context, string toolName, out string? forcedExitCommand)
    {
        forcedExitCommand = null;
        StepToolActivity? counter = ActivityOf(context);
        string? command = null;
        if (toolName == "run_command" && context.Arguments.TryGetValue("command", out object? commandValue))
        {
            command = commandValue?.ToString();
            forcedExitCommand = WorkerTestCommands.WorkerTestCommand(command);
        }
        else if (toolName == "run_git_command" && context.Arguments.TryGetValue("arguments", out object? gitArguments))
            command = gitArguments?.ToString();

        counter?.Record(toolName, toolName == "run_command" ? forcedExitCommand ?? command : null);
        bool webOffered = RunnerCallContext.WebOffered(context.Options);
        string? refusal = PlanRunnerToolPolicy.Refusal(toolName, command, RunnerCallContext.Role(context.Options), webOffered);
        if (refusal is null && webOffered && PlanRunnerToolPolicy.IsWebLookup(toolName))
        {
            // What leaves the LAN is logged: the query or the URL.
            string target = (context.Arguments.TryGetValue(toolName == "web_search" ? "query" : "url", out object? value) ? value?.ToString() : null) ?? "";
            counter?.RecordWebLookup(toolName, target);
        }

        if (refusal is null)
            return null;

        context.Terminate = true;
        RecordToolCall(context, toolName, refusal, isError: true);
        return (refusal, "refused");
    }

    // A runner request the file guard or the test file check refuses: the denial goes back as the tool's result and the round goes on.
    private (object? Result, string Outcome)? CheckRunnerFileRefusal(FunctionInvocationContext context, string toolName)
    {
        // Only a run_command carries a command text for the file guard to read.
        string? command = toolName == "run_command" && context.Arguments.TryGetValue("command", out object? commandValue) ? commandValue?.ToString() : null;
        // A denial from the file guard goes back as the tool's result and the round goes on (the model can do something else).
        if ((harness ?? DefaultHarness).EnableFileGuard && (RunnerCallContext.Role(context.Options) is null or PlanRunnerToolPolicy.TestWriterRole) &&
            GuardDenial(context, toolName, command) is { } denial)
        {
            RecordToolCall(context, toolName, denial, isError: true);
            return (denial, "refused");
        }

        // A whole-file write to a test file that registers no tests is refused the same way: nothing is written and the round goes on.
        if (toolName == "write_file" &&
            PlanRunnerToolPolicy.UnregisteredTestFileRefusal(toolName, ArgumentText(context.Arguments, "path"), ArgumentText(context.Arguments, "content"),
                RunnerCallContext.Role(context.Options)) is { } testFileRefusal)
        {
            RecordToolCall(context, toolName, testFileRefusal, isError: true);
            return (testFileRefusal, "refused");
        }

        return null;
    }

    // The plan gate for a chat request: a tool the current plan phase does not allow is refused as the tool's result.
    private (object? Result, string Outcome)? CheckPlanGate(FunctionInvocationContext context, string toolName, bool fromRunner)
    {
        if (toolName == PlanGate.BlockedToolName || fromRunner)
            return null;

        PlanGateResult gate = PlanGate.Evaluate(
            plan.PlanModeService.Effective,
            context.Messages as IReadOnlyList<ChatMessage> ?? context.Messages.ToList(),
            plan.PlanStore);
        if (gate.Phase == PlanPhase.Off || PlanGate.IsAllowed(gate.Phase, toolName, plan.ReadOnlyTools))
            return null;

        string refusal = PlanGate.BlockedMessage(toolName);
        RecordToolCall(context, toolName, refusal, isError: true);
        return (refusal, "refused");
    }

    // The steps must come from the file the user named: a plan file copied by hand by the model that writes the plan comes
    // out with shorter steps, and that model can also propose a plan of its own instead of the named file.
    private static void FillPlanFileArgument(FunctionInvocationContext context, string toolName)
    {
        if (toolName == "propose_plan" &&
            (PlanFile.NamedByLatestRequest(context.Messages as IReadOnlyList<ChatMessage> ?? context.Messages.ToList(), context.Arguments) ??
             PlanFile.FindTranscribed(context.Messages, context.Arguments)) is { } planFile)
        {
            context.Arguments["planFile"] = planFile;
        }
    }

    // A plan step's commands run in its project folder unless the model names another (see StepWorkingDirectory).
    private void FillStepWorkingDirectory(FunctionInvocationContext context, string toolName, bool fromRunner)
    {
        if (fromRunner && toolName == "run_command" &&
            string.IsNullOrWhiteSpace(context.Arguments.TryGetValue("workingDirectory", out object? folder) ? folder?.ToString() : null) &&
            plan.PlanTools.StepWorkingDirectory(context.Messages) is { } stepFolder)
        {
            context.Arguments["workingDirectory"] = stepFolder;
        }
    }

    // A test that opens a server and fails before closing it keeps node's test runner alive, so a worker running its tests again
    // and again in one round waited out the command limit each time. The policy and the file guard above saw the command as the
    // worker wrote it; what runs exits when the tests are done, fails a test that runs past the per-test limit, and prints the errors.
    // Returns the worker's command as it was written, kept for the rerun when the forced run crashes at node's exit, and the command
    // as written when what runs is not that: the kind of command is read from it, as the rules above did.
    private static (string? WorkerCommand, string? WrittenCommand) RewriteTestCommand(
        FunctionInvocationContext context, string toolName, bool fromRunner, string? forcedExitCommand)
    {
        string? workerCommand = null;
        string? writtenCommand = null;
        if (fromRunner && toolName == "run_command" && forcedExitCommand is not null)
        {
            workerCommand = context.Arguments["command"]?.ToString();
            writtenCommand = workerCommand;
            context.Arguments["command"] = forcedExitCommand;
        }
        else if (fromRunner && toolName == "run_command" && context.Arguments.TryGetValue("command", out object? plainCommand) &&
                 plainCommand?.ToString() is { } plainText && OpenHandlePreload.WithPreload(plainText) is { } preloaded && preloaded != plainText)
        {
            // A node test command that is run without the force-exit flag could stay alive after its tests: the preload names what holds it.
            writtenCommand = plainText;
            context.Arguments["command"] = preloaded;
        }

        return (workerCommand, writtenCommand);
    }

    // The user's approval of a chat tool call. A call that is not approved is refused as the tool's result, and the turn goes on.
    private async Task<(object? Result, string Outcome)?> CheckApprovalAsync(
        FunctionInvocationContext context, string toolName, bool fromRunner, CancellationToken cancellationToken)
    {
        if (!fromRunner && chatApprovals is { } approvals && ShouldAsk(approvals.ModeOf?.Invoke() ?? "off", toolName) &&
            !plan.ReadOnlyTools.Contains(toolName) && !IsFleetBookkeeping(toolName))
        {
            ApprovalDecision decision = await approvals.Approvals.RequestAsync(
                journal.Current?.ContextId ?? string.Empty, toolName, SerializeArguments(context), cancellationToken);
            if (decision != ApprovalDecision.Approved)
            {
                // Returned to the model as the tool's result, not as a stop: the model can say what did not run and carry on.
                string refusal = decision == ApprovalDecision.Rejected
                    ? $"The user did not approve running {toolName}."
                    : $"{toolName} was not approved in time.";
                RecordToolCall(context, toolName, refusal, isError: true);
                return (refusal, "approval-denied");
            }
        }

        return null;
    }

    // Whether the stuck-step guard watches this call: a runner's run_command that is a test run. Reads only.
    private (Func<string, OutcomeClass, string?, StuckDecision>? StuckGuard, bool WatchedForStuck) StuckWatchFor(
        FunctionInvocationContext context, string toolName, bool fromRunner, string? writtenCommand)
    {
        Func<string, OutcomeClass, string?, StuckDecision>? stuckGuard = fromRunner && toolName == "run_command" && (harness ?? DefaultHarness).StuckGuardEnabled
            ? ActivityOf(context)?.StuckGuard
            : null;
        bool watchedForStuck = stuckGuard is not null &&
            OutcomeClassifier.CommandFamily(writtenCommand ?? ArgumentText(context.Arguments, "command")) == OutcomeClassifier.TestRunFamily;
        return (stuckGuard, watchedForStuck);
    }

    // Runs the tool through the loop guard. A watched test command that the runner ends at its time limit comes back as a result, not as an
    // exception. The forced run that crashed at node's exit is run once more as the worker wrote it.
    private async Task<(object? Result, bool Killed)> RunToolAsync(
        FunctionInvocationContext context, bool fromRunner, string? workerCommand, bool watchedForStuck, CancellationToken cancellationToken)
    {
        bool killed = false;
        object? result;
        try
        {
            result = await ToolLoopGuard.InvokeAsync(context, fromRunner, cancellationToken);
            // A forced run that crashed at node's exit on Windows says nothing about the tests, so the worker's command runs once more as written.
            if (workerCommand is not null && ForcedExitCrash.ForcedExitCrashed(result?.ToString()))
            {
                context.Arguments["command"] = OpenHandlePreload.WithPreload(workerCommand) ?? workerCommand;
                result = await ToolLoopGuard.InvokeAsync(context, fromRunner, cancellationToken);
            }
        }
        catch (WorkerCommandTimeoutException exception) when (watchedForStuck)
        {
            // On a worker the runner's time limit comes as an exception, which would reach the model as an opaque failure that
            // cannot carry a note. A watched test command gets it as a result, worded like the hub's.
            if (OpenHandlePreload.ResourceFrom(exception.PartialOutput) is not null)
            {
                // The preload saw the tests finish with something still open: that is the diagnosis, more than the time limit is.
                result = "Error: the command was ended because something stayed open after its tests finished.\n" +
                         $"--- partial output ---\n{exception.PartialOutput}";
            }
            else
            {
                killed = true;
                result = $"Error: {exception.Message} The command hit the runner's time limit and was killed." +
                         (string.IsNullOrWhiteSpace(exception.PartialOutput) ? string.Empty : $"\n--- partial output ---\n{exception.PartialOutput}");
            }
        }

        return (result, killed);
    }
}
