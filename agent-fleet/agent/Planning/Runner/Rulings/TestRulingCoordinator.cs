using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace AgentFleet;

/// <summary>
/// What a ruling changed for the step: a note for the next round's feedback, and whether a frozen test was corrected (which
/// gives the step's rung its rounds back).
/// </summary>
/// <param name="PassesNow">The corrected test passes the step's check, so no model round is needed to say so.</param>
internal sealed record TestRulingOutcome(string? Note, bool TestCorrected, bool PassesNow = false);

/// <summary>
/// A step's model may say that a frozen test is wrong (dispute_test). When the failing check shows only frozen tests fail, an
/// independent model rules on it. A correction is written to the hub copy only when TestRuling.Guard accepts it, and every
/// ruling is logged with both hashes. A ruling that cannot be obtained changes nothing and never blocks the step.
/// </summary>
internal sealed partial class TestRulingCoordinator
{
    private readonly FleetPlanStore _store;
    private readonly PlanTools _tools;
    private readonly IStepAgent _agent;
    private readonly ILogger _logger;
    private readonly PlanRunnerOptions _options;
    private readonly PlanRunnerServices _services;
    private readonly StepBaselines _baselines;
    // Chooses the reviewer machine and the files a ruler is shown (see IndependentReviewers).
    private readonly IndependentReviewers _reviewers;

    /// <summary>
    /// The test rulings of one runner. They read and write the store, ask the agent, and run the step's check through the plan tools.
    /// The runner's options, services and step baselines are passed in too, so the rulings can be read and debugged on their own.
    /// </summary>
    internal TestRulingCoordinator(FleetPlanStore store, PlanTools tools, IStepAgent agent, ILogger logger, PlanRunnerOptions options,
        PlanRunnerServices services, StepBaselines baselines, IndependentReviewers reviewers)
    {
        _store = store;
        _tools = tools;
        _agent = agent;
        _logger = logger;
        _options = options;
        _services = services;
        _baselines = baselines;
        _reviewers = reviewers;
    }

    private static readonly TimeSpan RulingTimeLimit = TimeSpan.FromMinutes(8);

    // The most a ruler's first answer may run to. A ruler on a slow machine wrote more than 3000 tokens of analysis before its verdict.
    private const int RulingAnswerTokens = 1500;
    private const string TestWrongClass = nameof(TestRulingKind.TestWrong);
    private const string CodeWrongClass = nameof(TestRulingKind.CodeWrong);
    private const string NoVerdictClass = nameof(TestRulingKind.NoVerdict);
    private const string RefusedClass = "Refused";
    // A correction that was written, checked at once, and put back because it did not help.
    private const string UndoneClass = "Undone";
    private static readonly TestRulingOutcome NoRuling = new(null, false);

    internal void RecordDispute(PlanRecord plan, PlanStep step, int attempt, string tier, ModelAttemptResult model, int rung, int round,
        TestDisputeCall dispute)
    {
        StepEventScope at = StepEventScope.Of(plan, step, attempt, tier, model, rung, round);
        _store.AddEvent(at.PlanId, at.Event(RunEventKind.TestDisputed, RunText.Cut($"Tests: {dispute.Tests}. Reason: {dispute.Reason}", 1000)));
    }

    // One round's ruling context: the plan and step, the attempt's model, the round's run-log scope, the files it changed and the check's output.
    private sealed record RulingRound(PlanRecord Plan, PlanStep Step, ModelAttemptResult Model, StepEventScope At, IReadOnlyList<string> ChangedFiles,
        string CheckOutput);

    // A ruler's verdict on one round, with the failing items the ruling was asked about.
    private sealed record RulerVerdict(RulingRound Round, string Ruler, TestRulingVerdict Verdict, IReadOnlyList<string> Items);

    // One question put to a ruler: who answers, on which tier, the prompt, and the single test file its reply may name (when there is one).
    private sealed record RulerAsk(string Ruler, string ReviewerTier, string Prompt, string? OnlyPath);

    // A point where a ruling ends with nothing changed: the run-log class and the detail written for it.
    private sealed record RulingStop(string Verdict, string Detail);

    // One file a correction writes: its path, its full path, the bytes to write, the bytes it replaces (null for a new file), and the line changes.
    private sealed record FileWrite(string Path, string Full, byte[] Bytes, byte[]? Original, LineChange Change);

    private static readonly JsonSerializerOptions RulingJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private void RecordRuling(StepEventScope at, string verdict, string detail, string? node = null) =>
        _store.AddEvent(at.PlanId, at.Event(RunEventKind.TestRuling, RunText.Cut(detail, FleetPlanStore.MaxRulingDetailCharacters))
            with { Node = node ?? at.Node, FailureClass = verdict });

    /// <summary>
    /// Has an independent model rule on a test, when the round calls for it: a frozen test the step disputed, or the
    /// step's own tests after rounds failing only on them. Then keeps or drops the note that leads later failures.
    /// </summary>
    internal async Task<(TestRulingOutcome Ruling, PlanRecord Plan)> ArbitrateRoundAsync(StepRulings rulings, PlanRecord plan,
        PlanStep step, int attempt, string tier, ModelAttemptResult model, IReadOnlyList<string> changedFiles, StepCompletion result,
        int rung, int round, CancellationToken cancellationToken)
    {
        StepEventScope at = StepEventScope.Of(plan, step, attempt, tier, model, rung, round);
        string checkText = result.Output ?? result.Message;

        // An independent model rules on a frozen test the step disputed. A corrected test gives the rung its rounds back.
        TestRulingOutcome ruling = NoRuling;
        if (_options.TestFirst == TestFirstMode.On && model.Dispute is not null)
        {
            ruling = await RuleOnDisputeAsync(new RulingRound(plan, step, model, at, changedFiles, checkText), cancellationToken);
            plan = _store.Get(plan.Id) ?? plan;
        }

        // A test the step wrote itself may be the wrong side: after rounds in a row failing only on such tests, an
        // independent model rules on it. A test-first tests step only writes tests: its tests fail until the code exists, so it is left alone.
        if (_options.Harness.EnableArbiter && ruling.Note is null && !_options.IsTestFirstTestsStep(step))
        {
            IReadOnlyList<TestFileText> ownTests = ReadOwnTestFiles(plan, step);
            rulings.OwnTestRounds = OnlyOwnTestsFail(checkText, ownTests) ? rulings.OwnTestRounds + 1 : 0;
            if (rulings.OwnTestRounds >= _options.Harness.ArbiterAfterRounds)
            {
                ruling = await RuleOnOwnTestAsync(new RulingRound(plan, step, model, at, changedFiles, checkText), rulings.OwnTestRounds, ownTests,
                    cancellationToken);
                plan = _store.Get(plan.Id) ?? plan;
                rulings.OwnTestRounds = 0;
            }
        }

        if (ruling.Note is not null)
        {
            rulings.Note = ruling.Note;
            rulings.FailureLine = RulingFailure.Line(checkText);
        }
        else if (rulings.Note is not null && !RulingFailure.StillApplies(rulings.FailureLine, checkText))
        {
            // The failure the ruling was made for is gone and the check fails with another error: the note would send the
            // worker after something that is no longer there (measured, 13 rounds). The ruling is not given again.
            RecordRulingDropped(at, rulings.FailureLine, RulingFailure.Line(checkText));
            rulings.Note = null;
            rulings.FailureLine = null;
        }

        return (ruling, plan);
    }

    // Asks the ruler and reads its answer. A failed ask is logged and recorded here and returns null, so the ruling changes nothing.
    private async Task<RulerAnswer?> AskRulerAsync(RulingRound round, RulerAsk ask, string failureLog, CancellationToken cancellationToken)
    {
        IStepSession session = _agent.OpenSession(RulerRoleFor(ask.Ruler));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(RulingTimeLimit);
            using IDisposable? folder = HubProjectFolderScope.For(round.Plan);
            session.CapAnswer(RulingAnswerTokens);
            StepToolActivity firstAsk = TrackAsk(session);
            StepAgentReply reply = await session.SendAsync(ask.Prompt, ask.ReviewerTier, ask.Ruler, limit.Token);
            RulerAnswer answer = await ReadVerdictAsync(session, reply, clock.Elapsed, ask.ReviewerTier, ask.Ruler, cancellationToken, ask.OnlyPath,
                firstAsk);
            RecordRulerTiming(round.At, ask.Ruler, answer.Timing);
            return answer;
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            string detail = exception is OperationCanceledException
                ? $"The ruler ({ask.Ruler}) did not answer within {MachineAssignment.Duration(RulingTimeLimit)}; nothing changes."
                : $"The ruler ({ask.Ruler}) could not be reached: {exception.Message} Nothing changes.";
            _logger.LogWarning(exception, failureLog, round.At.PlanId, round.At.StepId);
            RecordRulerTiming(round.At, ask.Ruler,
                $"The ruler ({ask.Ruler}) {NoReplyWording} {MachineAssignment.Duration(clock.Elapsed)} ({(exception is OperationCanceledException ? "time limit reached" : exception.GetType().Name)}).");
            RecordRuling(round.At, "Unavailable", detail, ask.Ruler);
            return null;
        }
    }

    // The files the ruler is shown: the files the round changed, without the ones it is ruling on.
    private static IReadOnlyList<TestFileText> FilesShownToRuler(RulingRound round, string[] exceptPaths) =>
        IndependentReviewers.ReadFilesToReview(round.Plan, round.Step, round.ChangedFiles)
            .Where(file => !exceptPaths.Contains(file.Path, StringComparer.OrdinalIgnoreCase))
            .Select(file => new TestFileText(file.Path, file.Content)).ToArray();

    // Writes the files in order. A write that fails puts back the files already written and returns the failure's message; null when all were written.
    private static string? WriteAll(IReadOnlyList<FileWrite> writes)
    {
        var written = new List<FileWrite>();
        try
        {
            foreach (FileWrite write in writes)
            {
                File.WriteAllBytes(write.Full, write.Bytes);
                written.Add(write);
            }

            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            RestoreOriginals(written);
            return exception.Message;
        }
    }

    // Puts back the bytes each file held before its write. A file that did not exist before is left as it is.
    private static void RestoreOriginals(IEnumerable<FileWrite> writes)
    {
        foreach (FileWrite write in writes)
        {
            if (write.Original is not null)
            {
                File.WriteAllBytes(write.Full, write.Original);
            }
        }
    }

    // The diff the run log keeps for a correction: each file's path, then its removed and added lines.
    private static string DiffOf(IEnumerable<FileWrite> writes)
    {
        var diff = new StringBuilder();
        foreach (FileWrite write in writes)
        {
            diff.Append(write.Path).Append('\n');
            foreach (string line in write.Change.Removed) diff.Append("- ").Append(line).Append('\n');
            foreach (string line in write.Change.Added) diff.Append("+ ").Append(line).Append('\n');
        }

        return RunText.Cut(diff.ToString().TrimEnd(), 3000);
    }

    /// <summary>
    /// How much of a ruler's reply that gave no verdict the run log keeps: enough to see whether a verdict was there in some other
    /// form. A long reply keeps its start and its end, because a ruler that analyses first states its answer last.
    /// </summary>
    internal const int RulerReplyLogCharacters = 3600;

    /// <summary>The same, for the reply to the second ask, so both replies fit one event.</summary>
    internal const int RulerFollowUpLogCharacters = 1800;

    /// <summary>
    /// The verdict-only ask: its reply is a verdict line and one sentence or one paragraph, so two minutes is ample.
    /// </summary>
    private static readonly TimeSpan RulingFollowUpTimeLimit = TimeSpan.FromMinutes(2);

    // The most the verdict-only ask may run to: a verdict line and one sentence or paragraph, not the analysis.
    private const int RulingVerdictAnswerTokens = 400;

    /// <summary>
    /// The corrected-files ask, made after a test-wrong verdict that came without files. A complete test file is much longer than a
    /// verdict: on a slow machine (about 13 tokens a second) 3000 tokens take about 230 seconds, plus the prompt.
    /// </summary>
    private static readonly TimeSpan RulingFileTimeLimit = TimeSpan.FromMinutes(6);

    // The most the corrected-files ask may run to: one complete test file.
    private const int RulingFileAnswerTokens = 3000;

    internal static string RulerReplyForLog(string? text, int limit = RulerReplyLogCharacters)
    {
        string trimmed = (text ?? string.Empty).Trim();
        if (trimmed.Length <= limit) return trimmed;
        int head = limit * 2 / 3;
        return trimmed[..head].TrimEnd() + " ... " + trimmed[^(limit - head)..].TrimStart();
    }

    /// <summary>What a ruler's answer came to: the verdict it gave, the text for the log when it gave none, and how long each ask took.</summary>
    private readonly record struct RulerAnswer(TestRulingVerdict Verdict, string NoVerdictLog, string Timing);

    /// <summary>
    /// The run-log kind written once for every ruler ask: how long the ruler took and how long its reply was. Measured: rulings took
    /// 49 of 131 minutes in a live run and three of seven returned nothing, and nothing in the log said why.
    /// </summary>
    internal const string RulerTimingEvent = "ruler-timing";

    // The ruler reads files with tools, except on a machine whose window is small, where it answers from the prompt (see MachineProfile).
    private MachineProfile RulerProfile(string ruler) =>
        MachineProfile.For(_services.Fleet?.Nodes.FirstOrDefault(candidate => string.Equals(candidate.Name, ruler, StringComparison.OrdinalIgnoreCase)));

    private string RulerRoleFor(string ruler)
    {
        MachineProfile profile = RulerProfile(ruler);
        return profile.RulerReadsFiles ? PlanRunnerToolPolicy.TestRulingRole : PlanRunnerToolPolicy.TestRulingPromptOnlyRole;
    }

    // Each ruler ask is followed by its own activity, so the log can say how that ask ended and what it held (see StepToolActivity.DescribeEnd).
    private static StepToolActivity TrackAsk(IStepSession session)
    {
        var activity = new StepToolActivity();
        session.TrackActivity(activity);
        return activity;
    }

    private static string AskEnd(StepToolActivity? ask) => ask is null ? string.Empty : $" ({ask.DescribeEnd()})";

    private void RecordRulerTiming(StepEventScope at, string ruler, string text) =>
        _store.AddEvent(at.PlanId, at.Event(RulerTimingEvent, text) with { Node = ruler });

    // A reply with no verdict is answered once, in the same conversation, with a request for the verdict alone, which is short. Only a
    // test-wrong verdict gets a further ask, for the complete corrected files. Measured: three of three rulings in a live run opened with
    // analysis and gave no verdict, and each took about seven minutes. The verdict ask used to ask for the files as well, so on a slow
    // machine it ran to its cap, was cut off at four minutes, and its reply was thrown away.
    private async Task<RulerAnswer> ReadVerdictAsync(IStepSession session, StepAgentReply first, TimeSpan firstTook, string reviewerTier,
        string ruler, CancellationToken cancellationToken, string? onlyPath = null, StepToolActivity? firstAsk = null)
    {
        TestRulingVerdict verdict = TestRuling.Parse(first.Text);
        // An empty reply is asked again like a reply with no verdict line: measured, a ruler answered with no text at all, twice in one
        // run, and each time the ruling ended there with nothing said about why.
        string log = string.IsNullOrWhiteSpace(first.Text) ? "It gave no text." : RulerReplyForLog(first.Text);
        string timing = $"The ruler ({ruler}) answered after {MachineAssignment.Duration(firstTook)} with {(first.Text ?? string.Empty).Length} characters{AskEnd(firstAsk)}";
        if (verdict.Kind != TestRulingKind.NoVerdict)
        {
            return new RulerAnswer(verdict, log, timing + ".");
        }

        var clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(RulingFollowUpTimeLimit);
            session.CapAnswer(RulingVerdictAnswerTokens);
            StepToolActivity secondAsk = TrackAsk(session);
            StepAgentReply second = await session.SendAsync(TestRuling.VerdictRequest, reviewerTier, ruler, limit.Token);
            verdict = TestRuling.ParseVerdictOnly(second.Text);
            string askedLog = $"{log} Asked again for the verdict alone, it said: {RulerReplyForLog(second.Text, RulerFollowUpLogCharacters)}";
            string askedTiming = $"{timing}; asked again for the verdict alone, it answered after {MachineAssignment.Duration(clock.Elapsed)} with {(second.Text ?? string.Empty).Length} characters{AskEnd(secondAsk)}";
            return verdict.Kind == TestRulingKind.TestWrong
                ? await ReadCorrectedFilesAsync(session, reviewerTier, ruler, askedLog, askedTiming, cancellationToken, onlyPath)
                : new RulerAnswer(verdict, askedLog, askedTiming + ".");
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(exception, "The ruler ({Ruler}) did not answer the request for the verdict alone.", ruler);
            return new RulerAnswer(TestRulingVerdict.None, $"{log} Asked again for the verdict alone, it did not answer.",
                $"{timing}; asked again for the verdict alone, it gave no answer after {MachineAssignment.Duration(clock.Elapsed)}.");
        }
    }

    // The third ask, in the same conversation: the complete corrected files, with its own cap and time limit. Its failure never throws.
    // A reply with no file, or no reply in time, leaves the ruling with no verdict, and the log says that the verdict was test-wrong and
    // that no corrected file arrived. That phrase comes first, because the log is cut from its end. A reply with no file also says how
    // many fenced blocks and FILE lines it held, so a log shows whether the ruler wrote the file in a form the reading does not take.
    private async Task<RulerAnswer> ReadCorrectedFilesAsync(IStepSession session, string reviewerTier, string ruler, string log, string timing,
        CancellationToken cancellationToken, string? onlyPath = null)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(RulingFileTimeLimit);
            session.CapAnswer(RulingFileAnswerTokens);
            StepToolActivity filesAsk = TrackAsk(session);
            StepAgentReply reply = await session.SendAsync(TestRuling.FilesRequest, reviewerTier, ruler, limit.Token);
            TestRulingVerdict files = TestRuling.ParseFiles(reply.Text, onlyPath);
            string replyTiming = $"{timing}; asked for the corrected file(s), it answered after {MachineAssignment.Duration(clock.Elapsed)} with {(reply.Text ?? string.Empty).Length} characters{AskEnd(filesAsk)}";
            if (files.Kind == TestRulingKind.TestWrong)
            {
                return new RulerAnswer(files, log, replyTiming + ".");
            }

            (int fences, int fileLines) = TestRuling.CountShape(reply.Text);
            string shape = $"the reply held {fences} fenced block(s) and {fileLines} FILE line(s)";
            string said = string.IsNullOrWhiteSpace(reply.Text) ? "gave no text" : $"said: {RulerReplyForLog(reply.Text, RulerFollowUpLogCharacters)}";
            return new RulerAnswer(TestRulingVerdict.None,
                $"The verdict was TEST-WRONG, but no corrected file arrived: asked for the corrected file(s), it {said}. Shape: {shape}. {log}",
                replyTiming + $", and it held no file: {shape}.");
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(exception, "The ruler ({Ruler}) did not send the corrected files after a test-wrong verdict.", ruler);
            return new RulerAnswer(TestRulingVerdict.None,
                $"The verdict was TEST-WRONG, but no corrected file arrived: asked for the corrected file(s), it did not answer. {log}",
                $"{timing}; asked for the corrected file(s), it gave no answer after {MachineAssignment.Duration(clock.Elapsed)}.");
        }
    }
}
