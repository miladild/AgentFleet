using System.Text;
using System.Text.Json;

namespace AgentFleet;

internal sealed partial class TestRulingCoordinator
{
    private const int MaxRulerReplyCharacters = 2000;

    /// <summary>
    /// Whether every failing item of a check names a test in one of the step's own test files, with no compiler or build error.
    /// </summary>
    internal static bool OnlyOwnTestsFail(string? checkOutput, IReadOnlyList<TestFileText> ownTestFiles) =>
        ownTestFiles.Count > 0 &&
        TestDispute.Evaluate(new TestDisputeState(TestFirstOn: true, OrdinaryStep: true, HasFrozenFiles: true, Disputed: true, RulingsMade: 0, UnresolvedAsks: 0),
            checkOutput, ownTestFiles).Due;

    // The run-log wording of a ruler ask that got no reply. The dispute path writes the same words (see RecordRulerTiming).
    internal const string NoReplyWording = "gave no reply after";

    /// <summary>
    /// The rulings of a step that ended with no usable answer, and the asks that got no reply: a ruling with no verdict, a refused or
    /// undone correction, and an ask whose ruler-timing event says it got no reply. A ruling that ended unavailable after its ask is
    /// counted through that ask. Only an ask writes a ruler-timing event, so a ruler skipped because its machine was not ready is not counted.
    /// </summary>
    internal static int UnresolvedAsks(IEnumerable<PlanRunEvent> events)
    {
        PlanRunEvent[] all = events.ToArray();
        return all.Count(runEvent => runEvent.Kind == RunEventKind.TestRuling && runEvent.FailureClass is NoVerdictClass or RefusedClass or UndoneClass) +
            all.Count(runEvent => runEvent.Kind == RulerTimingEvent && runEvent.Detail.Contains(NoReplyWording, StringComparison.Ordinal));
    }

    // The test files the step lists that were not in the project when the step began, as the hub copy holds them now.
    private IReadOnlyList<TestFileText> ReadOwnTestFiles(PlanRecord plan, PlanStep step)
    {
        var files = new List<TestFileText>();
        if (string.IsNullOrWhiteSpace(plan.WorkingDirectory) || _baselines.FilesAtStart(plan, step) is not { } before)
        {
            return files;
        }

        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(plan.WorkingDirectory));
        string[] declared = FleetPlanContext.DeclaredPaths(plan, step).ToArray();
        foreach (string full in FleetPlanContext.SnapshotFiles(root).Order(StringComparer.OrdinalIgnoreCase))
        {
            string relative = Path.GetRelativePath(root, full).Replace('\\', '/');
            if (before.Contains(full) || !TestPaths.IsTestPath(relative) || !declared.Any(path => FleetPlanContext.Names(path, full)))
            {
                continue;
            }

            try
            {
                files.Add(new TestFileText(relative, File.ReadAllText(full)));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                continue;
            }
        }

        return files;
    }

    /// <summary>
    /// A step's model may write a wrong test and then spend every round changing correct code to satisfy it: measured, two live runs
    /// of three were stopped that way, and the model said in its own words what was wrong with its test without ever changing it.
    /// When a step's check has failed for a number of rounds in a row, and every failing test is in a test file the step created and
    /// lists, a model that did not write either side rules on it, as it does on a disputed fixed test. A correction is written to the
    /// hub copy only when TestRuling.Guard accepts it, and every ruling is logged. A ruling that cannot be obtained changes nothing.
    /// </summary>
    private async Task<TestRulingOutcome> RuleOnOwnTestAsync(RulingRound round, int roundsFailing, IReadOnlyList<TestFileText> ownTests,
        CancellationToken cancellationToken)
    {
        RulingRound latest = round with { Plan = _store.Get(round.Plan.Id) ?? round.Plan };
        if (OwnTestsSettled(latest.Plan, latest.Step))
        {
            return NoRuling;
        }

        (string reviewerTier, string? ruler, string? unavailable) = _reviewers.ChooseReviewer(latest.Plan, latest.Step, latest.Model);
        if (ruler is null)
        {
            RecordRuling(latest.At, "Unavailable", $"No independent model is available to rule on the step's own failing test ({unavailable}); nothing changes.");
            return NoRuling;
        }

        IReadOnlyList<string> items = TestDispute.FailingItems(latest.CheckOutput);
        IReadOnlyList<TestFileText> holding = TestDispute.Holding(ownTests, items);
        // The test file under dispute, when there is exactly one: a lone fenced block in the reply is taken as its text.
        string? onlyPath = holding.Count == 1 ? holding[0].Path : null;
        string[] testPaths = holding.Select(file => file.Path).ToArray();
        string said = string.IsNullOrWhiteSpace(latest.Model.Summary) ? "(nothing)" : RunText.Cut(latest.Model.Summary.Trim(), MaxRulerReplyCharacters);
        var parts = new TestRulingParts(latest.Plan, latest.Step, holding, latest.CheckOutput, said, FilesShownToRuler(latest, testPaths), OwnTest: true);
        string prompt = TestRuling.BuildPrompt(parts, maxCharacters: RulerProfile(ruler).RulerPromptCharacters);
        RulerAsk ask = new(ruler, reviewerTier, prompt, onlyPath);
        if (await AskRulerAsync(latest, ask, "Plan {PlanId} step {StepId}: the ruling on the step's own test failed.", cancellationToken)
            is not { } answer)
        {
            return NoRuling;
        }

        string why = $"The check failed {roundsFailing} rounds in a row on tests the step wrote ({string.Join(", ", testPaths)}).";
        return await JudgeOwnTestAsync(new RulerVerdict(latest, ruler, answer.Verdict, items), ownTests, why, answer, cancellationToken);
    }

    // The ruler's verdict on the step's own test: code wrong keeps the step's code to change, test wrong applies the correction.
    private async Task<TestRulingOutcome> JudgeOwnTestAsync(RulerVerdict ruling, IReadOnlyList<TestFileText> ownTests, string why, RulerAnswer answer,
        CancellationToken cancellationToken)
    {
        RulingRound round = ruling.Round;
        switch (answer.Verdict.Kind)
        {
            case TestRulingKind.CodeWrong:
                string note = $"An independent model read the failing test this step wrote and found it right, so the code must change: {answer.Verdict.Paragraph}";
                RecordRuling(round.At, CodeWrongClass,
                    $"{why} The ruler ({ruling.Ruler}) found the test right: {RunText.Summarize(answer.Verdict.Paragraph)}{RulingFailureText(round.CheckOutput)}{RulingNoteMarker}{note}",
                    ruling.Ruler);
                return new TestRulingOutcome(note, false);
            case TestRulingKind.TestWrong:
                return await ApplyOwnTestCorrectionAsync(ruling, ownTests, why, cancellationToken);
            default:
                RecordRuling(round.At, NoVerdictClass, $"{why} The ruler ({ruling.Ruler}) gave no usable verdict: {answer.NoVerdictLog} Nothing changes.",
                    ruling.Ruler);
                return NoRuling;
        }
    }

    // A step's own tests are not ruled on again once a ruling settled them, once a note is carried, or after too many asks got no usable answer.
    private bool OwnTestsSettled(PlanRecord plan, PlanStep step)
    {
        PlanRunEvent[] earlierEvents = _store.StepEventsSinceRetry(plan.Id, step.Id);
        return earlierEvents.Any(runEvent => runEvent.Kind == RunEventKind.TestRuling && runEvent.FailureClass is TestWrongClass or CodeWrongClass) ||
            CarriedRulingNote(_store, plan.Id, step.Id) is not null ||
            UnresolvedAsks(earlierEvents) >= TestDispute.MaxUnresolvedAsks;
    }

    // Every file is checked before the first write; a write that fails puts back the files already written. The written correction
    // is then checked at once (see CheckCorrectionAsync) and put back when it does not help.
    private async Task<TestRulingOutcome> ApplyOwnTestCorrectionAsync(RulerVerdict ruling, IReadOnlyList<TestFileText> ownTests, string why,
        CancellationToken cancellationToken)
    {
        RulingRound round = ruling.Round;
        string ruler = ruling.Ruler;
        if (TestRuling.Guard(ownTests, ruling.Verdict.Files, ruling.Items) is { } refusal)
        {
            RecordRuling(round.At, RefusedClass, $"{why} The ruler ({ruler}) asked for a correction that is refused, so nothing changed: {refusal}.", ruler);
            return NoRuling;
        }

        (IReadOnlyList<FileWrite> writes, RulingStop? stop) = PlanOwnTestWrites(round.Plan, ruling.Verdict.Files, ownTests, why);
        if (stop is not null)
        {
            RecordRuling(round.At, stop.Verdict, stop.Detail, ruler);
            return NoRuling;
        }

        if (WriteAll(writes) is { } writeFailure)
        {
            RecordRuling(round.At, "Unavailable", $"{why} The corrected test could not be written ({writeFailure}), so nothing changed.", ruler);
            return NoRuling;
        }

        (bool passesNow, string? undoneBecause) = await CheckCorrectionAsync(round.Plan, round.Step, ruling.Items, cancellationToken);
        if (undoneBecause is not null)
        {
            RestoreOriginals(writes);
            RecordRuling(round.At, UndoneClass,
                $"{why} The ruler ({ruler}) ruled the test wrong, but {undoneBecause}, so the correction was undone and the test is as the step wrote it.", ruler);
            return NoRuling;
        }

        string names = string.Join(", ", ruling.Verdict.Files.Select(file => file.Path));
        string detail = JsonSerializer.Serialize(new { verdict = TestWrongClass, ruler, ownTest = true, why, files = names, diff = DiffOf(writes) },
            RulingJson);
        RecordRuling(round.At, TestWrongClass, detail, ruler);
        string then = passesNow
            ? "With the corrected test the step's check passes now: keep it as it is and change nothing else the check does not ask for."
            : "Keep the corrected test as it is and make the code pass it.";
        return new TestRulingOutcome(
            $"An independent model ruled that the failing test this step wrote was wrong and corrected it: {names}. {then}", true, passesNow);
    }

    // Reads each file the correction names and plans its write. A file that cannot be read again, or changed while the ruler was working, stops the correction.
    private static (IReadOnlyList<FileWrite> Writes, RulingStop? Stop) PlanOwnTestWrites(PlanRecord plan, IReadOnlyList<TestFileText> files,
        IReadOnlyList<TestFileText> ownTests, string why)
    {
        string root = Path.GetFullPath(plan.WorkingDirectory!);
        var writes = new List<FileWrite>();
        foreach (TestFileText file in files)
        {
            string full = Path.GetFullPath(Path.Combine(root, file.Path.Replace('/', Path.DirectorySeparatorChar)));
            TestFileText snapshot = ownTests.First(candidate => string.Equals(candidate.Path, file.Path, StringComparison.Ordinal));
            byte[] original;
            try
            {
                original = File.ReadAllBytes(full);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return ([], new RulingStop("Unavailable", $"{why} The test {file.Path} could not be read again ({exception.Message}), so nothing changed."));
            }

            string existing = Encoding.UTF8.GetString(original).TrimStart('﻿');
            if (existing != snapshot.Text.TrimStart('﻿'))
            {
                return ([], new RulingStop(RefusedClass,
                    $"{why} The test {file.Path} changed while the ruler was working, so the correction was not written and nothing changed."));
            }

            string lineEnd = existing.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            string text = file.Text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", lineEnd, StringComparison.Ordinal);
            byte[] encoded = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(text);
            bool bom = original is [0xEF, 0xBB, 0xBF, ..];
            writes.Add(new FileWrite(file.Path, full, bom ? [0xEF, 0xBB, 0xBF, .. encoded] : encoded, original, LineDiff.Compute(existing, text)));
        }

        return (writes, null);
    }

    /// <summary>
    /// Runs the step's check on the hub copy right after a correction was written, before any model round. Measured: one correction
    /// left the same assertion failing and the step lost 20 minutes before a second ruling; another removed an import a passing test
    /// still used. A correction is kept when the check passes, or when it fails on fewer of the same tests and on no new one. Returns
    /// why it must be put back otherwise; a check that cannot run keeps the correction, as before this check existed.
    /// </summary>
    private async Task<(bool PassesNow, string? UndoBecause)> CheckCorrectionAsync(PlanRecord plan, PlanStep step, IReadOnlyList<string> before,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(step.Verify))
        {
            return (false, null);
        }

        (bool passed, string output) checkedRun;
        try
        {
            using (WorkerWorkspaceContext.Suspend())
            {
                checkedRun = await _tools.RunRepairCommandAsync(plan, step.Verify, cancellationToken);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogWarning(exception, "Plan {PlanId} step {StepId}: the check after a test correction could not run.", plan.Id, step.Id);
            return (false, null);
        }

        (bool passed, string output) = checkedRun;
        if (passed)
        {
            return (true, null);
        }

        if (StepAcceptance.CommandMissing(output))
        {
            return (false, null);
        }

        IReadOnlyList<string> after = TestDispute.FailingItems(output);
        string[] added = after.Where(item => !before.Contains(item, StringComparer.Ordinal)).ToArray();
        if (added.Length > 0)
        {
            return (false, $"with its correction the check fails on tests that did not fail before ({string.Join(", ", added.Take(StepAcceptance.FinalCheckNamesShown))})");
        }

        return after.Count > 0 && after.Count < before.Count
            ? (false, null)
            : (false, $"with its correction the check still fails: {RunText.Cut(output, StepAcceptance.FinalCheckDetailCharacters)}");
    }
}
