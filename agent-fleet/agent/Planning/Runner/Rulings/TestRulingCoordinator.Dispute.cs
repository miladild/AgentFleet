using System.Text;
using System.Text.Json;

namespace AgentFleet;

internal sealed partial class TestRulingCoordinator
{
    private async Task<TestRulingOutcome> RuleOnDisputeAsync(RulingRound round, CancellationToken cancellationToken)
    {
        RulingRound latest = round with { Plan = _store.Get(round.Plan.Id) ?? round.Plan };
        IReadOnlyList<TestFileText> frozen = ReadFrozenTestFiles(latest.Plan);
        PlanRunEvent[] earlierRulings = _store.StepEventsSinceRetry(latest.Plan.Id, latest.Step.Id)
            .Where(runEvent => runEvent.Kind == RunEventKind.TestRuling).ToArray();
        int rulingsMade = earlierRulings.Count(runEvent => runEvent.FailureClass is TestWrongClass or CodeWrongClass) +
            (CarriedRulingNote(_store, latest.Plan.Id, latest.Step.Id) is not null && !earlierRulings.Any(runEvent => runEvent.FailureClass is CodeWrongClass) ? 1 : 0);
        TestDisputeCall? dispute = latest.Model.Dispute;
        int unresolvedAsks = earlierRulings.Count(runEvent => runEvent.FailureClass is NoVerdictClass or RefusedClass);
        var state = new TestDisputeState(_options.TestFirst == TestFirstMode.On, !_options.IsTestFirstTestsStep(latest.Step),
            latest.Plan.FrozenTests is { Count: > 0 }, dispute is not null, rulingsMade, unresolvedAsks);
        TestRulingDue due = TestDispute.Evaluate(state, latest.CheckOutput, frozen);
        if (dispute is null || !due.Due)
        {
            if (dispute is not null)
            {
                RecordRuling(latest.At, "NotDue", $"The disputed test was not ruled on: {due.Reason}.");
            }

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
        // The file under dispute, when there is exactly one: a lone fenced block in the reply is taken as its text.
        string? onlyPath = holding.Count == 1 ? holding[0].Path : null;
        var parts = new TestRulingParts(latest.Plan, latest.Step, holding, latest.CheckOutput, dispute.Reason, FilesShownToRuler(latest, []));
        string prompt = TestRuling.BuildPrompt(parts, maxCharacters: RulerProfile(ruler).RulerPromptCharacters);
        RulerAsk ask = new(ruler, reviewerTier, prompt, onlyPath);
        if (await AskRulerAsync(latest, ask, "Plan {PlanId} step {StepId}: the test ruling failed.", cancellationToken) is not { } answer)
        {
            return NoRuling;
        }

        return JudgeDispute(new RulerVerdict(latest, ruler, answer.Verdict, items), frozen, answer);
    }

    // The ruler's verdict on a disputed frozen test: code wrong keeps the test, test wrong applies the correction.
    private TestRulingOutcome JudgeDispute(RulerVerdict ruling, IReadOnlyList<TestFileText> frozen, RulerAnswer answer)
    {
        RulingRound round = ruling.Round;
        switch (answer.Verdict.Kind)
        {
            case TestRulingKind.CodeWrong:
                string note = $"An independent model read the disputed test and found it right: {answer.Verdict.Paragraph}";
                RecordRuling(round.At, CodeWrongClass,
                    $"The ruler ({ruling.Ruler}) found the test right: {RunText.Summarize(answer.Verdict.Paragraph)}{RulingFailureText(round.CheckOutput)}{RulingNoteMarker}{note}",
                    ruling.Ruler);
                return new TestRulingOutcome(note, false);
            case TestRulingKind.TestWrong:
                return ApplyCorrection(ruling, frozen);
            default:
                RecordRuling(round.At, nameof(TestRulingKind.NoVerdict),
                    $"The ruler ({ruling.Ruler}) gave no usable verdict: {answer.NoVerdictLog} Nothing changes.", ruling.Ruler);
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
            RecordRuling(round.At, stop.Verdict, stop.Detail, ruler);
            return NoRuling;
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

    // Reads each file the correction names and plans its write. A file outside the project, or one that changed while the ruler was working, stops the correction.
    private static (IReadOnlyList<FileWrite> Writes, RulingStop? Stop) PlanCorrectionWrites(PlanRecord plan, string ruler,
        IReadOnlyList<TestFileText> files, IReadOnlyList<TestFileText> frozen)
    {
        string root = Path.GetFullPath(plan.WorkingDirectory!);
        var writes = new List<FileWrite>();
        foreach (TestFileText file in files)
        {
            string full = Path.GetFullPath(Path.Combine(root, file.Path.Replace('/', Path.DirectorySeparatorChar)));
            if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                return ([], new RulingStop(RefusedClass, $"The ruler ({ruler}) named a file outside the project, so nothing changed."));
            }

            string existing = File.Exists(full) ? File.ReadAllText(full) : string.Empty;
            // The ruler read the file when the ruling began; a file changed since then is not the one the correction was made for.
            if (frozen.FirstOrDefault(snapshot => string.Equals(snapshot.Path, file.Path, StringComparison.Ordinal)) is { } snapshot &&
                snapshot.Text != existing)
            {
                return ([], new RulingStop(RefusedClass,
                    $"The frozen test {file.Path} changed while the ruler was working, so the correction was not written and nothing changed."));
            }

            string lineEnd = existing.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            string text = file.Text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", lineEnd, StringComparison.Ordinal);
            byte[]? original = File.Exists(full) ? File.ReadAllBytes(full) : null;
            // A file that starts with a byte order mark keeps it, as the file it replaces does.
            byte[] encoded = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(text);
            bool bom = original is { Length: >= 3 } && original[0] == 0xEF && original[1] == 0xBB && original[2] == 0xBF;
            writes.Add(new FileWrite(file.Path, full, bom ? [0xEF, 0xBB, 0xBF, .. encoded] : encoded, original, LineDiff.Compute(existing, text)));
        }

        return (writes, null);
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
            string full = Path.GetFullPath(Path.Combine(root, frozen.Path.Replace('/', Path.DirectorySeparatorChar)));
            if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !File.Exists(full))
            {
                continue;
            }

            try
            {
                files.Add(new TestFileText(frozen.Path, File.ReadAllText(full)));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                continue;
            }
        }

        return files;
    }

    // The names of the failing frozen tests when a step ended without a passing check, its model disputed a frozen test, no
    // correction was applied for the step, no ruler found the test right, and the failures are all frozen tests; otherwise
    // null. Same evaluation as a ruling, without the setting and the ruling count, which are the caller's concern.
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
        var state = new TestDisputeState(TestFirstOn: true, OrdinaryStep: true, HasFrozenFiles: true, Disputed: true, RulingsMade: 0, UnresolvedAsks: 0);
        if (!TestDispute.Evaluate(state, lastCheckOutput, frozen).Due)
        {
            return null;
        }

        return string.Join(", ", TestDispute.FailingItems(lastCheckOutput).Take(5));
    }
}
