using System.Diagnostics;
using Microsoft.Extensions.AI;

namespace AgentFleet;

/// <summary>
/// The tool call invoker policy: enforces plan approval, tool availability by phase,
/// iteration limits, termination conditions for plan steps, and, when the config turns it on,
/// the user's approval of chat tool calls (see ChatApprovals).
/// </summary>
internal sealed partial class FleetFunctionInvoker(
    FleetContextJournal journal,
    ILogger toolLoopLogger,
    FleetPlanCallPolicy plan,
    ChatApprovalPolicy? chatApprovals = null,
    HarnessOptions? harness = null)
{
    /// <summary>
    /// Tools that run commands, run git or send HTTP requests. The "risky" approval level asks the user only about these.
    /// </summary>
    internal static readonly IReadOnlySet<string> RiskyTools = new HashSet<string>(StringComparer.Ordinal)
    {
        "run_command", "run_git_command", "http_request"
    };

    private static readonly HarnessOptions DefaultHarness = new();

    private static bool ShouldAsk(string level, string toolName) => level switch
    {
        "off" => false,
        "risky" => RiskyTools.Contains(toolName),
        _ => true
    };

    // What the checks before a call leave for the run. A refusal ends the call; the other fields are what the run uses.
    private sealed record CallChecks(
        (object? Result, string Outcome)? Refusal,
        string? WorkerCommand = null,
        Func<string, OutcomeClass, string?, StuckDecision>? StuckGuard = null,
        bool WatchedForStuck = false,
        bool TestRun = false);

    /// <summary>
    /// Runs one tool call the model asked for, inside a telemetry activity that records the tool's name and outcome.
    /// A failure is marked on the activity and rethrown to the caller.
    /// </summary>
    public async ValueTask<object?> InvokeAsync(FunctionInvocationContext context, CancellationToken cancellationToken)
    {
        string toolName = context.Function.Name;
        Activity? activity = Activity.Current;
        Activity? ownedActivity = null;
        if (activity?.DisplayName.StartsWith("execute_tool", StringComparison.Ordinal) != true)
            activity = ownedActivity = FleetTelemetry.Source.StartActivity($"tool {toolName}", ActivityKind.Internal);
        activity?.SetTag("fleet.tool", toolName);
        try
        {
            // The outcome comes from the path that produced the result: a tool's own text can say "refused" and still have run.
            (object? result, string outcome) = await InvokeCoreAsync(context, cancellationToken);
            activity?.SetTag("fleet.result_chars", result?.ToString()?.Length ?? 0);
            activity?.SetTag("fleet.tool_outcome", outcome);
            return result;
        }
        catch (Exception)
        {
            activity?.SetTag("fleet.tool_outcome", "error");
            activity?.SetStatus(ActivityStatusCode.Error);
            throw;
        }
        finally
        {
            ownedActivity?.Dispose();
        }
    }

    private string? GuardDenial(FunctionInvocationContext context, string toolName, string? command)
    {
        if (toolName == "run_command")
        {
            return FileGuard.CommandDenial(command);
        }

        // A conversation with no plan marker still gets the protection: nothing it could name makes a protected file writable.
        (string? WorkingDirectory, IReadOnlyList<string> DeclaredPaths)? scope = plan.PlanTools.Scopes.RunningStepScope(context.Messages);
        return FileGuard.FileToolDenial(toolName, context.Arguments, scope?.WorkingDirectory, scope?.DeclaredPaths ?? []);
    }

    // The step's folder, the untracked files listed before a test run, and the files the step names, or null when the call is not a
    // test run that a plan step's worker starts.
    private async Task<(string Folder, IReadOnlyList<string>? Before, IReadOnlyList<string> Planned)?> StartTestRunAsync(
        FunctionInvocationContext context, bool fromRunner, CancellationToken cancellationToken)
    {
        if (!fromRunner || context.Function.Name != "run_command" ||
            OutcomeClassifier.CommandFamily(context.Arguments.TryGetValue("command", out object? command) ? command?.ToString() : null) != "test-run")
        {
            return null;
        }

        if (plan.PlanTools.Scopes.RunningStepScope(context.Messages) is not { } scope || scope.WorkingDirectory is not { } folder)
        {
            return null;
        }

        return (folder, await plan.PlanTools.Git.UntrackedFilesAsync(folder, cancellationToken), scope.DeclaredPaths);
    }

    private async ValueTask<(object? Result, string Outcome)> InvokeCoreAsync(FunctionInvocationContext context, CancellationToken cancellationToken)
    {
        string toolName = context.Function.Name;
        CallChecks checks = await CheckCallAsync(context, toolName, RunnerCallContext.IsRunnerCall(context.Options), cancellationToken);
        if (checks.Refusal is { } refusal)
        {
            return refusal;
        }

        try
        {
            return await RunCheckedCallAsync(context, checks, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            RecordToolCall(context, toolName, exception.Message, isError: true);
            throw;
        }
    }

    // The checks before a call runs, in the order below, and that order is part of the safety behaviour. A refusal ends the
    // whole call at once: the refusal is the tool's result, and the turn goes on unless the check also ends it.
    private async Task<CallChecks> CheckCallAsync(FunctionInvocationContext context, string toolName, bool fromRunner, CancellationToken cancellationToken)
    {
        // Runner requests: the tool policy, then the file guard, then the check of whole-file writes to test files.
        string? forcedExitCommand = null;
        if (fromRunner)
        {
            if (CheckRunnerRequest(context, toolName, out forcedExitCommand) is { } refused)
            {
                return new CallChecks(refused);
            }

            if (CheckRunnerFileRefusal(context, toolName) is { } denied)
            {
                return new CallChecks(denied);
            }
        }

        // Chat requests: the plan gate, by the plan phase.
        if (CheckPlanGate(context, toolName, fromRunner) is { } gated)
        {
            return new CallChecks(gated);
        }

        // The arguments are fixed before anything below reads them: the plan file, the step folder and the test command.
        FillPlanFileArgument(context, toolName);
        FillStepWorkingDirectory(context, toolName, fromRunner);
        (string? workerCommand, string? writtenCommand) = RewriteTestCommand(context, toolName, fromRunner, forcedExitCommand);

        // The user answers a chat tool call before it runs, after the gate and the argument fixes above, so the arguments
        // shown are the ones that run. The plan runner is exempt: an approved plan runs unattended by design.
        if (await CheckApprovalAsync(context, toolName, fromRunner, cancellationToken) is { } approvalDenied)
        {
            return new CallChecks(approvalDenied);
        }

        // A step attempt's test commands are watched for the same kind of result coming back again and again, however each is written.
        (Func<string, OutcomeClass, string?, StuckDecision>? stuckGuard, bool watchedForStuck) = StuckWatchFor(context, toolName, fromRunner, writtenCommand);
        // A step attempt's test commands are also watched for the same failing tests coming back after edits, however each is written.
        bool testRun = fromRunner && toolName == "run_command" &&
            OutcomeClassifier.CommandFamily(writtenCommand ?? ArgumentText(context.Arguments, "command")) == OutcomeClassifier.TestRunFamily;
        return new CallChecks(null, workerCommand, stuckGuard, watchedForStuck, testRun);
    }

    // The run of a call that passed its checks, then the notes and the turn end that follow the result.
    private async Task<(object? Result, string Outcome)> RunCheckedCallAsync(FunctionInvocationContext context, CallChecks checks, CancellationToken cancellationToken)
    {
        string toolName = context.Function.Name;
        bool fromRunner = RunnerCallContext.IsRunnerCall(context.Options);

        // A test run in a plan step's folder may leave files behind: the ones it created are removed once it ends (see TestRunLeftovers).
        var testRun = await StartTestRunAsync(context, fromRunner, cancellationToken);
        (object? result, bool killed) = await RunToolAsync(context, fromRunner, checks.WorkerCommand, checks.WatchedForStuck, cancellationToken);
        string ranText = result?.ToString() ?? string.Empty;
        StuckDecision stuck = checks.WatchedForStuck ? StuckDecisionFor(checks.StuckGuard!, ranText, killed) : default;

        result = ExplainOpenHandle(context, toolName, fromRunner, result, new CommandRunOutcome(killed, checks.WatchedForStuck, stuck));

        if (testRun is { } started)
        {
            result = await RemoveTestRunLeftoversAsync(started, result, cancellationToken);
        }

        if (fromRunner)
        {
            result = ApplyRunnerGuards(context, result, stuck);
            result = ApplyRepeatedRunWatch(context, toolName, result);
            result = ApplyEditLoopWatch(context, toolName, result, checks.TestRun ? (ranText, killed) : null);
        }

        RecordToolCall(context, toolName, result?.ToString() ?? string.Empty, isError: false);

        // The turn-ending flags come next, then the repair round and the rounds-left note, in that order.
        EndTurnIfNeeded(context, toolName, fromRunner, result);
        if (fromRunner)
        {
            result = ApplyRepairRound(context, toolName, result);
        }

        result = AddRoundsLeftNote(context, fromRunner, result);

        string text = result?.ToString() ?? string.Empty;
        return (result, text.StartsWith("Error:", StringComparison.OrdinalIgnoreCase) ? "error" : "ok");
    }

    // What the stuck-step guard makes of a test command's result. A command the runner killed at its time limit says so at the start
    // of its result (on a worker it is the exception that was turned into one), and the exit code is the result's leading line.
    private static StuckDecision StuckDecisionFor(Func<string, OutcomeClass, string?, StuckDecision> guard, string text, bool killed) =>
        guard(OutcomeClassifier.TestRunFamily, OutcomeClassifier.OfRunnerResult(PlanCheckOutput.ExitCodeOf(text), killed, text), text);

    private static StepToolActivity? ActivityOf(FunctionInvocationContext context) =>
        RunnerCallContext.Activity(context.Options);

    // The text of a tool argument, or null when the call leaves it out.
    private static string? ArgumentText(IReadOnlyDictionary<string, object?> arguments, string name) =>
        CustomToolRunner.ValueOf(arguments.TryGetValue(name, out object? value) ? value : null);

    private void RecordToolCall(FunctionInvocationContext context, string toolName, string result, bool isError)
    {
        if (toolName is "record_decision" or "search_context")
        {
            return;
        }

        journal.RecordToolExecution(context.CallContent?.CallId, toolName, SerializeArguments(context), result, isError || ToolReturnedError(result));
    }

    private static string SerializeArguments(FunctionInvocationContext context)
    {
        try
        {
            return System.Text.Json.JsonSerializer.Serialize(context.Arguments);
        }
        catch (Exception)
        {
            return "(arguments could not be serialised)";
        }
    }

    // The plan proposal and the durable record change nothing on a machine, and a plan is approved separately in its
    // review, so asking about these would only repeat the question.
    private static bool IsFleetBookkeeping(string toolName) =>
        toolName is "propose_plan" or "record_decision" or "search_context" or PlanGate.BlockedToolName;

    private static bool ToolReturnedError(string result) => ToolLoopGuard.IsError(result);
}
