using System.Text;
using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>Running a step's check, its repair command and its frozen tests, the folder it runs in, and shortening what the check printed.</summary>
internal sealed partial class PlanTools
{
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
        return (result.StartsWith("Exit code: 0", StringComparison.Ordinal), ShortenCheckOutput(FailureLocation.ProjectRelative(result, plan.WorkingDirectory)));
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

    /// <summary>
    /// The project folder of the plan step a conversation carries out, from the plan marker in the step's prompt.
    /// Measured: a worker ran the step's check with run_command and no folder, so it ran in the backend's own folder,
    /// could not find the project's tsx, and spent eight minutes trying to install it globally.
    /// </summary>
    public string? StepWorkingDirectory(IEnumerable<Microsoft.Extensions.AI.ChatMessage> messages)
    {
        foreach (Microsoft.Extensions.AI.ChatMessage message in messages)
        {
            if (message.Role == Microsoft.Extensions.AI.ChatRole.User && PlanMarker.FindMarkerId(message.Text) is { } id)
            {
                return _store.Get(id)?.WorkingDirectory is { } folder && Directory.Exists(folder) ? folder : null;
            }
        }

        return null;
    }

    /// <summary>
    /// The project folder and the files named by the plan step a conversation carries out (the running steps of the plan its prompt
    /// names; every step when none is marked running), for the file guard. Null when the conversation carries no plan marker.
    /// </summary>
    public (string? WorkingDirectory, IReadOnlyList<string> DeclaredPaths)? RunningStepScope(IEnumerable<Microsoft.Extensions.AI.ChatMessage> messages)
    {
        foreach (Microsoft.Extensions.AI.ChatMessage message in messages)
        {
            if (message.Role == Microsoft.Extensions.AI.ChatRole.User && PlanMarker.FindMarkerId(message.Text) is { } id)
            {
                if (_store.Get(id) is not { } plan)
                {
                    return null;
                }

                PlanStep[] running = [.. plan.Steps.Where(step => step.Status == StepStatus.Running)];
                IEnumerable<PlanStep> scope = running.Length > 0 ? running : plan.Steps;
                return (plan.WorkingDirectory, scope.SelectMany(step => FleetPlanContext.DeclaredPaths(plan, step)).Distinct().ToArray());
            }
        }

        return null;
    }

    /// <summary>
    /// A long check output as the next attempt sees it. Only the end fits, but the end of a test run is the detail of
    /// its last failure: with four holiday tests failing, the retry was shown one of them and fixed only that. So the
    /// lines that name failures and totals, from the whole output, come before the end.
    /// </summary>
    internal static string ShortenCheckOutput(string result)
    {
        if (result.Length <= MaxVerifyOutputCharacters)
        {
            return result;
        }

        StringBuilder summary = FailureAndTotalLines(result);
        string end = "..." + result[^MaxVerifyOutputCharacters..];
        return summary.Length == 0 ? end : $"Lines naming failures and totals:\n{summary}\nThe end of the output:\n{end}";
    }

    // The lines of a long output that name a failure or a total, each kept once, within the summary's size limit.
    private static StringBuilder FailureAndTotalLines(string result)
    {
        var summary = new StringBuilder();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        bool frameWanted = false;
        foreach (string line in result.Split('\n'))
        {
            string text = line.Trim();
            if (text.StartsWith("at ", StringComparison.Ordinal))
            {
                // The first project frame after a failure line is where that failure happened; the frames after it are its callers.
                if (frameWanted && text.Length <= 200 && FailureLocation.NamesProjectFile(text) && seen.Add(text) &&
                    summary.Length + text.Length < MaxCheckSummaryCharacters)
                {
                    summary.Append(text).Append('\n');
                    frameWanted = false;
                }

                continue;
            }

            if (!FailureOrTotalLine().IsMatch(text))
            {
                continue;
            }

            frameWanted = true;
            if (text.Length is > 0 and <= 200 && seen.Add(text) && summary.Length + text.Length < MaxCheckSummaryCharacters)
            {
                summary.Append(text).Append('\n');
            }
        }

        return summary;
    }

    // The first line of a command's result: the exit code the shell reported, when it reported one.
    [GeneratedRegex(@"^Exit code: (-?\d+)")]
    private static partial Regex ExitCodeLine();

    /// <summary>The exit code a command's result starts with, or null when the result names none (the command did not report one).</summary>
    internal static int? ExitCodeOf(string result) =>
        ExitCodeLine().Match(result) is { Success: true } match && int.TryParse(match.Groups[1].ValueSpan, out int code) ? code : null;

    // node:test and TAP (✖, "not ok", "ℹ fail 4"), jest and vitest ("Tests: 4 failed"), dotnet test ("Failed!"),
    // pytest ("FAILED"), tsc ("error TS2345").
    [GeneratedRegex(@"✖|✗|\bnot ok\b|\bfail(?:ed|ing|ures?|s)?\b|\berror\b|^(?:#|ℹ)\s*(?:tests|pass|fail)\b|\bTests?:", RegexOptions.IgnoreCase)]
    private static partial Regex FailureOrTotalLine();

    [GeneratedRegex(@"^\s*(?:[-*•]|\d+[.)])\s+")]
    private static partial Regex LeadingBullet();

    [GeneratedRegex(@"[.!?:](?=\s)|\n")]
    private static partial Regex TitleBoundary();
}
