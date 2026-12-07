namespace AgentFleet;

/// <summary>
/// Asking the rulers and reading their answers: the first ask, the verdict-only ask after a reply with no verdict, and the
/// corrected-files ask after a test-wrong verdict. Each ask has its own time limit and token cap.
/// </summary>
internal sealed partial class TestRulingCoordinator
{
    private static readonly TimeSpan RulingTimeLimit = TimeSpan.FromMinutes(8);

    // The most a ruler's first answer may run to. A ruler on a slow machine wrote more than 3000 tokens of analysis before its verdict.
    private const int RulingAnswerTokens = 1500;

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

    /// <summary>
    /// The run-log kind written once for every ruler ask: how long the ruler took and how long its reply was. Measured: rulings took
    /// 49 of 131 minutes in a live run and three of seven returned nothing, and nothing in the log said why.
    /// </summary>
    internal const string RulerTimingEvent = "ruler-timing";

    // Asks the ruler and reads its answer. A failed ask is logged and recorded here and returns null, so the ruling changes nothing.
    private async Task<RulerAnswer?> AskRulerAsync(RulingRound round, RulerAsk ask, string failureLog, CancellationToken cancellationToken)
    {
        IStepSession session = _agent.OpenSession(RulerRoleFor(ask.Ruler));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            using var limit = LimitedTo(cancellationToken, RulingTimeLimit);
            using IDisposable? folder = HubProjectFolderScope.For(round.Plan.WorkingDirectory);
            session.CapAnswer(RulingAnswerTokens);
            StepToolActivity firstAsk = TrackAsk(session);
            StepAgentReply reply = await session.SendAsync(ask.Prompt, ask.ReviewerTier, ask.Ruler, limit.Token);
            RulerAnswer answer = await ReadVerdictAsync(session, ask, new RulerReply(reply, clock.Elapsed, firstAsk), cancellationToken);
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

    // The test file under dispute, when there is exactly one: a lone fenced block in the reply is taken as its text.
    private static string? LoneTestPath(IReadOnlyList<TestFileText> holding) => holding.Count == 1 ? holding[0].Path : null;

    // The files the ruler is shown: the files the round changed, without the ones it is ruling on.
    private static IReadOnlyList<TestFileText> FilesShownToRuler(RulingRound round, string[] exceptPaths) =>
        [.. IndependentReviewers.ReadFilesToReview(round.Plan, round.Step, round.ChangedFiles)
            .Where(file => !exceptPaths.Contains(file.Path, StringComparer.OrdinalIgnoreCase))
            .Select(file => new TestFileText(file.Path, file.Content))];

    // A linked source that cancels after the time limit, or as soon as the caller cancels.
    private static CancellationTokenSource LimitedTo(CancellationToken cancellationToken, TimeSpan limit)
    {
        CancellationTokenSource source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        source.CancelAfter(limit);
        return source;
    }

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

    /// <summary>What the log says when a code-wrong answer ran to its cap, so its paragraph may be incomplete and is not forwarded.</summary>
    internal const string CutOffWording = "The answer was cut off by its length cap, so its paragraph is not forwarded.";

    /// <summary>What the log says when a code-wrong paragraph names only tests that the check never reported.</summary>
    internal const string UnsupportedWording = "Its paragraph names tests that are not in the check's failure output, so it is not forwarded.";

    private static string AskEnd(StepToolActivity? ask) => ask is null ? string.Empty : $" ({ask.DescribeEnd()})";

    private void RecordRulerTiming(StepEventScope at, string ruler, string text) =>
        _store.AddEvent(at.PlanId, at.Event(RulerTimingEvent, text) with { Node = ruler });

    // A reply with no verdict is answered once, in the same conversation, with a request for the verdict alone, which is short. Only a
    // test-wrong verdict gets a further ask, for the complete corrected files. Measured: three of three rulings in a live run opened with
    // analysis and gave no verdict, and each took about seven minutes. Asking for the files in the verdict ask as well would run it to
    // its cap on a slow machine, where it is cut off at four minutes and its reply is thrown away.
    private async Task<RulerAnswer> ReadVerdictAsync(IStepSession session, RulerAsk ask, RulerReply first, CancellationToken cancellationToken)
    {
        TestRulingVerdict verdict = TestRuling.Parse(first.Reply.Text);
        // An empty reply is asked again like a reply with no verdict line: measured, a ruler answered with no text at all, twice in one
        // run, and each time the ruling ended there with nothing said about why.
        string log = string.IsNullOrWhiteSpace(first.Reply.Text) ? "It gave no text." : RulerReplyForLog(first.Reply.Text);
        string timing = $"The ruler ({ask.Ruler}) answered after {MachineAssignment.Duration(first.Took)} with {(first.Reply.Text ?? string.Empty).Length} characters{AskEnd(first.Activity)}";
        if (verdict.Kind == TestRulingKind.CodeWrong && first.Activity is { EndedByLength: true })
        {
            return new RulerAnswer(TestRulingVerdict.None, $"{log} {CutOffWording}", timing + ".");
        }

        if (verdict.Kind != TestRulingKind.NoVerdict)
        {
            return new RulerAnswer(verdict, log, timing + ".");
        }

        var clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            using var limit = LimitedTo(cancellationToken, RulingFollowUpTimeLimit);
            session.CapAnswer(RulingVerdictAnswerTokens);
            StepToolActivity secondAsk = TrackAsk(session);
            StepAgentReply second = await session.SendAsync(TestRuling.VerdictRequest, ask.ReviewerTier, ask.Ruler, limit.Token);
            verdict = TestRuling.ParseVerdictOnly(second.Text);
            var asked = new RulerAnswerLog(
                $"{log} Asked again for the verdict alone, it said: {RulerReplyForLog(second.Text, RulerFollowUpLogCharacters)}",
                $"{timing}; asked again for the verdict alone, it answered after {MachineAssignment.Duration(clock.Elapsed)} with {(second.Text ?? string.Empty).Length} characters{AskEnd(secondAsk)}");
            if (verdict.Kind == TestRulingKind.CodeWrong && secondAsk.EndedByLength)
            {
                return new RulerAnswer(TestRulingVerdict.None, $"{asked.Log} {CutOffWording}", asked.Timing + ".");
            }

            return verdict.Kind == TestRulingKind.TestWrong
                ? await ReadCorrectedFilesAsync(session, ask, asked, cancellationToken)
                : new RulerAnswer(verdict, asked.Log, asked.Timing + ".");
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(exception, "The ruler ({Ruler}) did not answer the request for the verdict alone.", ask.Ruler);
            return new RulerAnswer(TestRulingVerdict.None, $"{log} Asked again for the verdict alone, it did not answer.",
                $"{timing}; asked again for the verdict alone, it gave no answer after {MachineAssignment.Duration(clock.Elapsed)}.");
        }
    }

    // The third ask, in the same conversation: the complete corrected files, with its own cap and time limit. Its failure never throws.
    // A reply with no file, or no reply in time, leaves the ruling with no verdict, and the log says that the verdict was test-wrong and
    // that no corrected file arrived. That phrase comes first, because the log is cut from its end. A reply with no file also says how
    // many fenced blocks and FILE lines it held, so a log shows whether the ruler wrote the file in a form the reading does not take.
    private async Task<RulerAnswer> ReadCorrectedFilesAsync(IStepSession session, RulerAsk ask, RulerAnswerLog soFar,
        CancellationToken cancellationToken)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            using var limit = LimitedTo(cancellationToken, RulingFileTimeLimit);
            session.CapAnswer(RulingFileAnswerTokens);
            StepToolActivity filesAsk = TrackAsk(session);
            StepAgentReply reply = await session.SendAsync(TestRuling.FilesRequest, ask.ReviewerTier, ask.Ruler, limit.Token);
            TestRulingVerdict files = TestRuling.ParseFiles(reply.Text, ask.OnlyPath);
            string replyTiming = $"{soFar.Timing}; asked for the corrected file(s), it answered after {MachineAssignment.Duration(clock.Elapsed)} with {(reply.Text ?? string.Empty).Length} characters{AskEnd(filesAsk)}";
            if (files.Kind == TestRulingKind.TestWrong)
            {
                return new RulerAnswer(files, soFar.Log, replyTiming + ".");
            }

            (int fences, int fileLines) = TestRuling.CountShape(reply.Text);
            string shape = $"the reply held {fences} fenced block(s) and {fileLines} FILE line(s)";
            string said = string.IsNullOrWhiteSpace(reply.Text) ? "gave no text" : $"said: {RulerReplyForLog(reply.Text, RulerFollowUpLogCharacters)}";
            return new RulerAnswer(TestRulingVerdict.None,
                $"The verdict was TEST-WRONG, but no corrected file arrived: asked for the corrected file(s), it {said}. Shape: {shape}. {soFar.Log}",
                replyTiming + $", and it held no file: {shape}.");
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(exception, "The ruler ({Ruler}) did not send the corrected files after a test-wrong verdict.", ask.Ruler);
            return new RulerAnswer(TestRulingVerdict.None,
                $"The verdict was TEST-WRONG, but no corrected file arrived: asked for the corrected file(s), it did not answer. {soFar.Log}",
                $"{soFar.Timing}; asked for the corrected file(s), it gave no answer after {MachineAssignment.Duration(clock.Elapsed)}.");
        }
    }

    /// <summary>
    /// The text of a ruler's reply as the run log keeps it: trimmed, and when it is longer than the limit, its start and its end
    /// joined by an ellipsis, so the end (where a ruler that analyses first states its answer) is kept.
    /// </summary>
    internal static string RulerReplyForLog(string? text, int limit = RulerReplyLogCharacters)
    {
        string trimmed = (text ?? string.Empty).Trim();
        if (trimmed.Length <= limit) return trimmed;
        int head = limit * 2 / 3;
        return trimmed[..head].TrimEnd() + " ... " + trimmed[^(limit - head)..].TrimStart();
    }
}
