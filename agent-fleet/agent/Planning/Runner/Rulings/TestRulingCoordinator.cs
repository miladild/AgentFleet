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

    private void RecordRuling(PlanRecord plan, PlanStep step, int attempt, string tier, ModelAttemptResult model, int rung, int round,
        string verdict, string detail, string? node = null)
    {
        StepEventScope at = StepEventScope.Of(plan, step, attempt, tier, model, rung, round);
        _store.AddEvent(at.PlanId, at.Event(RunEventKind.TestRuling, RunText.Cut(detail, FleetPlanStore.MaxRulingDetailCharacters))
            with { Node = node ?? model.ModelNode ?? model.Machine, FailureClass = verdict });
    }

    /// <summary>
    /// Has an independent model rule on a test, when the round calls for it: a frozen test the step disputed, or the
    /// step's own tests after rounds failing only on them. Then keeps or drops the note that leads later failures.
    /// </summary>
    internal async Task<(TestRulingOutcome Ruling, PlanRecord Plan)> ArbitrateRoundAsync(StepRulings rulings, PlanRecord plan,
        PlanStep step, int attempt, string tier, ModelAttemptResult model, IReadOnlyList<string> changedFiles, StepCompletion result,
        int rung, int round, CancellationToken cancellationToken)
    {
        // An independent model rules on a frozen test the step disputed. A corrected test gives the rung its rounds back.
        TestRulingOutcome ruling = NoRuling;
        if (_options.TestFirst == TestFirstMode.On && model.Dispute is not null)
        {
            ruling = await RuleOnDisputeAsync(plan, step, attempt, tier, model, changedFiles, result.Output ?? result.Message,
                rung, round, cancellationToken);
            plan = _store.Get(plan.Id) ?? plan;
        }

        // A test the step wrote itself may be the wrong side: after rounds in a row failing only on such tests, an
        // independent model rules on it. A step that only writes tests is left alone: its tests fail until the code exists.
        if (_options.Harness.EnableArbiter && ruling.Note is null && step.Kind != "tests")
        {
            string checkText = result.Output ?? result.Message;
            IReadOnlyList<TestFileText> ownTests = ReadOwnTestFiles(plan, step);
            rulings.OwnTestRounds = OnlyOwnTestsFail(checkText, ownTests) ? rulings.OwnTestRounds + 1 : 0;
            if (rulings.OwnTestRounds >= _options.Harness.ArbiterAfterRounds)
            {
                ruling = await RuleOnOwnTestAsync(plan, step, attempt, tier, model, changedFiles, checkText, ownTests, rulings.OwnTestRounds,
                    rung, round, cancellationToken);
                plan = _store.Get(plan.Id) ?? plan;
                rulings.OwnTestRounds = 0;
            }
        }

        string checkTextNow = result.Output ?? result.Message;
        if (ruling.Note is not null)
        {
            rulings.Note = ruling.Note;
            rulings.FailureLine = RulingFailure.Line(checkTextNow);
        }
        else if (rulings.Note is not null && !RulingFailure.StillApplies(rulings.FailureLine, checkTextNow))
        {
            // The failure the ruling was made for is gone and the check fails with another error: the note would send the
            // worker after something that is no longer there (measured, 13 rounds). The ruling is not given again.
            RecordRulingDropped(plan, step, attempt, tier, model, rung, round, rulings.FailureLine, RulingFailure.Line(checkTextNow));
            rulings.Note = null;
            rulings.FailureLine = null;
        }

        return (ruling, plan);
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

    private static string Duration(TimeSpan delay) => MachineAssignment.Duration(delay);

    private void RecordRulerTiming(PlanRecord plan, PlanStep step, int attempt, string tier, ModelAttemptResult model, int rung, int round,
        string ruler, string text)
    {
        StepEventScope at = StepEventScope.Of(plan, step, attempt, tier, model, rung, round);
        _store.AddEvent(at.PlanId, at.Event(RulerTimingEvent, text) with { Node = ruler });
    }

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
        string timing = $"The ruler ({ruler}) answered after {Duration(firstTook)} with {(first.Text ?? string.Empty).Length} characters{AskEnd(firstAsk)}";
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
            string askedTiming = $"{timing}; asked again for the verdict alone, it answered after {Duration(clock.Elapsed)} with {(second.Text ?? string.Empty).Length} characters{AskEnd(secondAsk)}";
            return verdict.Kind == TestRulingKind.TestWrong
                ? await ReadCorrectedFilesAsync(session, reviewerTier, ruler, askedLog, askedTiming, cancellationToken, onlyPath)
                : new RulerAnswer(verdict, askedLog, askedTiming + ".");
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(exception, "The ruler ({Ruler}) did not answer the request for the verdict alone.", ruler);
            return new RulerAnswer(TestRulingVerdict.None, $"{log} Asked again for the verdict alone, it did not answer.",
                $"{timing}; asked again for the verdict alone, it gave no answer after {Duration(clock.Elapsed)}.");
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
            string replyTiming = $"{timing}; asked for the corrected file(s), it answered after {Duration(clock.Elapsed)} with {(reply.Text ?? string.Empty).Length} characters{AskEnd(filesAsk)}";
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
                $"{timing}; asked for the corrected file(s), it gave no answer after {Duration(clock.Elapsed)}.");
        }
    }
}
