using System.Text.Json;

namespace AgentFleet;

/// <summary>
/// The dispute path of the test rulings: rules on a frozen test that the step's model disputed, applies the correction only when
/// the ruler says the test is wrong and the guard accepts it, and says whether a suspected test is due for a ruling.
/// </summary>
internal sealed partial class TestRulingCoordinator
{
    /// <summary>Asks an independent ruler about a disputed frozen test, when one is due, and judges the verdict.</summary>
    private async Task<TestRulingOutcome> RuleOnDisputeAsync(RulingRound round, CancellationToken cancellationToken)
    {
        RulingRound latest = round with { Plan = _store.Get(round.Plan.Id) ?? round.Plan };
        IReadOnlyList<TestFileText> frozen = ReadFrozenTestFiles(latest.Plan);
        TestDisputeCall? dispute = latest.Model.Dispute;
        TestRulingDue due = DisputeDue(latest, frozen);
        if (dispute is null)
        {
            return NoRuling;
        }

        if (!due.Due)
        {
            RecordRuling(latest.At, "NotDue", $"The disputed test was not ruled on: {due.Reason}.");
            return NoRuling;
        }

        (string reviewerTier, string? ruler, string? unavailable) = _reviewers.ChooseReviewer(latest.Plan, latest.Step, latest.Model);
        if (ruler is null)
        {
            RecordRuling(latest.At, "Unavailable", $"No independent model is available to rule on the disputed test ({unavailable}); nothing changes.");
            return NoRuling;
        }

        IReadOnlyList<string> items = TestDispute.FailingItems(latest.CheckOutput);
        IReadOnlyList<TestFileText> holding = TestDispute.Holding(frozen, items);
        var parts = new TestRulingParts(latest.Plan, latest.Step, new TestRulingFiles(holding, FilesShownToRuler(latest, [])),
            new TestRulingEvidence(latest.CheckOutput, dispute.Reason));
        string prompt = TestRuling.BuildPrompt(parts, maxCharacters: RulerProfile(ruler).RulerPromptCharacters);
        RulerAsk ask = new(ruler, reviewerTier, prompt, LoneTestPath(holding));
        if (await AskRulerAsync(latest, ask, "Plan {PlanId} step {StepId}: the test ruling failed.", cancellationToken) is not { } answer)
        {
            return NoRuling;
        }

        return JudgeDispute(new RulerVerdict(latest, ruler, answer.Verdict, items), frozen, answer);
    }

    // Whether a disputed frozen test is due for a ruling. The rulings and unresolved asks already made in this step count against it.
    private TestRulingDue DisputeDue(RulingRound latest, IReadOnlyList<TestFileText> frozen)
    {
        PlanRunEvent[] earlierRulings = [.. _store.StepEventsSinceRetry(latest.Plan.Id, latest.Step.Id).Where(runEvent => runEvent.Kind == RunEventKind.TestRuling)];
        int rulingsMade = earlierRulings.Count(runEvent => runEvent.FailureClass is TestWrongClass or CodeWrongClass) +
            (CarriedRulingNote(_store, latest.Plan.Id, latest.Step.Id) is not null && !earlierRulings.Any(runEvent => runEvent.FailureClass is CodeWrongClass) ? 1 : 0);
        int unresolvedAsks = earlierRulings.Count(runEvent => runEvent.FailureClass is NoVerdictClass or RefusedClass);
        var state = new TestDisputeState(_options.TestFirst == TestFirstMode.On, !_options.IsTestFirstTestsStep(latest.Step),
            latest.Plan.FrozenTests is { Count: > 0 }, latest.Model.Dispute is not null, new RulingTally(rulingsMade, unresolvedAsks));
        return TestDispute.Evaluate(state, latest.CheckOutput, frozen);
    }

    // The ruler's verdict on a disputed frozen test: code wrong keeps the test, test wrong applies the correction.
    private TestRulingOutcome JudgeDispute(RulerVerdict ruling, IReadOnlyList<TestFileText> frozen, RulerAnswer answer)
    {
        RulingRound round = ruling.Round;
        switch (answer.Verdict.Kind)
        {
            case TestRulingKind.CodeWrong when !RulingEvidence.Supports(answer.Verdict.Paragraph, round.CheckOutput):
                RecordRuling(round.At, NoVerdictClass, $"The ruler ({ruling.Ruler}) gave no usable verdict: {UnsupportedWording} Nothing changes.", ruling.Ruler);
                return NoRuling;
            case TestRulingKind.CodeWrong:
                string paragraph = RulingNote.ForWorker(answer.Verdict.Paragraph, [.. round.Step.Files], round.CheckOutput);
                string note = $"An independent model read the disputed test and found it right: {paragraph}";
                RecordRuling(round.At, CodeWrongClass,
                    $"The ruler ({ruling.Ruler}) found the test right: {RunText.Summarize(paragraph)}{RulingFailureText(round.CheckOutput)}{RulingNoteMarker}{note}",
                    ruling.Ruler);
                return new TestRulingOutcome(note, false);
            case TestRulingKind.TestWrong:
                return ApplyCorrection(ruling, frozen);
            default:
                RecordRuling(round.At, NoVerdictClass, $"The ruler ({ruling.Ruler}) gave no usable verdict: {answer.NoVerdictLog} Nothing changes.",
                    ruling.Ruler);
                return NoRuling;
        }
    }

    // The correction is written to the hub copy (the accepted one) and its hash recorded, and only then does the step continue
    // against it. Every file is checked before the first write; a write that fails puts back the files already written.
    private TestRulingOutcome ApplyCorrection(RulerVerdict ruling, IReadOnlyList<TestFileText> frozen)
    {
        RulingRound round = ruling.Round;
        string ruler = ruling.Ruler;
        if (TestRuling.Guard(frozen, ruling.Verdict.Files, ruling.Items) is { } refusal)
        {
            RecordRuling(round.At, RefusedClass, $"The ruler ({ruler}) asked for a correction that is refused, so nothing changed: {refusal}.", ruler);
            return NoRuling;
        }

        (IReadOnlyList<FileWrite> writes, RulingStop? stop) = PlanCorrectionWrites(round.Plan, ruler, ruling.Verdict.Files, frozen);
        if (stop is not null)
        {
            return StopWith(round.At, stop, ruler);
        }

        if (WriteAll(writes) is { } writeFailure)
        {
            RecordRuling(round.At, "Unavailable", $"The corrected test could not be written ({writeFailure}), so nothing changed.", ruler);
            return NoRuling;
        }

        var amended = new List<object>();
        foreach (FileWrite write in writes)
        {
            (int stepId, string before) = FrozenHashOf(round.Plan, write.Path);
            string after = _store.SaveFrozenContent(round.Plan.Id, write.Bytes);
            _store.AmendFrozenFile(round.Plan.Id, stepId, write.Path, after);
            amended.Add(new { path = write.Path, before, after });
        }

        // The hashes come first in the detail, so a cut for length takes only the diff at its end.
        string detail = JsonSerializer.Serialize(new { verdict = TestWrongClass, ruler, files = amended, diff = DiffOf(writes) }, RulingJson);
        RecordRuling(round.At, TestWrongClass, detail, ruler);
        string names = string.Join(", ", ruling.Verdict.Files.Select(file => file.Path));
        return new TestRulingOutcome(
            $"These fixed test files were corrected after an independent model ruled that the test was wrong, and the step continues against the corrected tests: {names}.",
            true);
    }

    // The step that fixed the file and the hash it was accepted with (the hash the store holds now).
    private static (int StepId, string Sha256) FrozenHashOf(PlanRecord plan, string path)
    {
        foreach (PlanFrozenTestSet set in plan.FrozenTests ?? [])
        {
            PlanFrozenTestFile? file = set.Files.FirstOrDefault(candidate => string.Equals(candidate.Path, path, StringComparison.Ordinal));
            if (file is not null) return (set.StepId, file.Sha256);
        }

        return (0, string.Empty);
    }

    // The frozen test files as the hub copy holds them. A file that cannot be read is left out, so a ruling never sees a partial set.
    private static IReadOnlyList<TestFileText> ReadFrozenTestFiles(PlanRecord plan)
    {
        var files = new List<TestFileText>();
        if (plan.FrozenTests is null || string.IsNullOrWhiteSpace(plan.WorkingDirectory))
        {
            return files;
        }

        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(plan.WorkingDirectory));
        foreach (PlanFrozenTestFile frozen in plan.FrozenTests.SelectMany(set => set.Files))
        {
            string full = FullPathIn(root, frozen.Path);
            if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !File.Exists(full))
            {
                continue;
            }

            try
            {
                files.Add(new TestFileText(frozen.Path, File.ReadAllText(full)));
            }
            catch (Exception exception) when (FileErrors.IsExpected(exception))
            {
                continue;
            }
        }

        return files;
    }

    /// <summary>
    /// The names of up to five failing frozen tests, when a step ended without a passing check, its model disputed a frozen
    /// test, no correction was applied for the step, no ruler found the test right, and every failure is a frozen test;
    /// otherwise null. It uses the same evaluation as a ruling, without the setting and the ruling count, which the caller checks.
    /// </summary>
    internal string? SuspectTestNames(PlanRecord plan, PlanStep step, string? lastCheckOutput)
    {
        PlanRunEvent[] earlier = _store.StepEventsSinceRetry(plan.Id, step.Id);
        if (!earlier.Any(runEvent => runEvent.Kind == RunEventKind.TestDisputed) ||
            earlier.Any(runEvent => runEvent.Kind == RunEventKind.TestRuling && runEvent.FailureClass is TestWrongClass or CodeWrongClass))
        {
            return null;
        }

        PlanRecord latest = _store.Get(plan.Id) ?? plan;
        IReadOnlyList<TestFileText> frozen = ReadFrozenTestFiles(latest);
        var state = new TestDisputeState(TestFirstOn: true, OrdinaryStep: true, HasFrozenFiles: true, Disputed: true, Rulings: new RulingTally(0, 0));
        if (!TestDispute.Evaluate(state, lastCheckOutput, frozen).Due)
        {
            return null;
        }

        return string.Join(", ", TestDispute.FailingItems(lastCheckOutput).Take(5));
    }
}
