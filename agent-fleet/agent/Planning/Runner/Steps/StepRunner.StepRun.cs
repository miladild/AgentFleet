using System.Diagnostics;

namespace AgentFleet;

// The loop of one step: its state, its attempts and rounds. The phases of a round are in the other StepRunner.StepRun files.
internal sealed partial class StepRunner
{
    /// <summary>
    /// The loop of one step. The values it carries from round to round are fields: the plan and the step (both change during the
    /// loop), the last failure, the ladder and the routing, the test rulings, the conversation and the rest of the step's state.
    /// A round is one method (RunRoundAsync) that calls one method per phase, in the order the phases happen.
    /// </summary>
    private sealed partial class StepRun
    {
        /// <summary>How a round ends: the step goes on in the same attempt, is done, or stopped (parked or blocked).</summary>
        private enum RoundResult { Continue, StepDone, StepStopped }

        private readonly StepRunner _runner;
        private readonly CancellationToken _cancellationToken;
        private readonly bool _deferPlanBlock;
        private readonly int _firstAttempt;
        private readonly StepConversation _chat;
        private readonly StepRouting _routing;
        private readonly StepLadder _ladder;
        private readonly StepRulings _rulings;
        private readonly string? _hub;
        private readonly bool _hubAllowed;

        private PlanRecord _plan;
        private PlanStep _step;
        private string? _lastFailure;
        private int? _bestFailing;
        private TimeSpan _worked;
        private bool _verifyOnly;
        private RoundOutcome? _lastRound;
        private string? _lastCheckOutput;
        private string? _lastUnverified;
        private bool _lastReviewFailed;
        private string? _handover;
        private StepCheckpoint? _best;
        private RollbackNote? _rollback;
        private bool _gaveUp;

        /// <summary>The values a round captures before it asks the model. The tier and the number are read before the ladder or the step can change.</summary>
        private sealed record RoundStart(int Attempt, string Tier, int Round, bool Rewrite, DateTimeOffset StartedAt);

        /// <summary>The conversation a round is sent: whether it asks for whole files, and the message (null when the conversation is told the whole task).</summary>
        private sealed record RoundMessage(bool Rewrite, string? RepairMessage, string? Brief, bool BriefHasPacket);

        /// <summary>Reads the state the step starts with: its earlier rounds since its last retry, its rung, the hub and the carried ruling.</summary>
        public StepRun(StepRunner runner, PlanRecord plan, PlanStep step, CancellationToken cancellationToken, int firstAttempt,
            string? previousFailure, bool deferPlanBlock, string? initialModelOverride, string? initialWorkspaceOverride,
            IStepSession? continuingSession)
        {
            _runner = runner;
            _plan = plan;
            _step = step;
            _cancellationToken = cancellationToken;
            _firstAttempt = firstAttempt;
            _deferPlanBlock = deferPlanBlock;
            _lastFailure = previousFailure;

            PlanRunEvent[] earlierEvents = runner._store.StepEventsSinceRetry(plan.Id, step.Id);
            _routing = new StepRouting(initialModelOverride, initialWorkspaceOverride,
                earlierEvents.Count(runEvent => runEvent.Kind == RunEventKind.Waiting));
            _ladder = new StepLadder(RepairLadder.PositionFrom(earlierEvents));
            _bestFailing = RepairLadder.BestFailing(earlierEvents);
            _rulings = new StepRulings(TestRulingCoordinator.CarriedRulingOf(runner._store, plan.Id, step.Id));
            if (_rulings.Note is not null && !string.IsNullOrWhiteSpace(_lastFailure)) _lastFailure = _rulings.Lead(_lastFailure);
            _worked = TimeSpan.FromSeconds(earlierEvents
                .Where(runEvent => runEvent.Kind == RunEventKind.RoundClassified).Sum(runEvent => runEvent.DurationSeconds ?? 0));
            _hub = runner._services.Fleet?.Nodes.SingleOrDefault(node => node.Fallback)?.Name;
            _hubAllowed = _hub is not null && runner._services.AllowsHubRescue(plan, step);

            // A restart loses the open conversation, but not the rung: a step that had climbed to the hub stays on it.
            if (_routing.ModelOverride is null && _ladder.Rung >= RepairLadder.HubRung && _hubAllowed)
            {
                _routing.ModelOverride = _hub;
            }

            _chat = new StepConversation(continuingSession);
        }

        // The rounds of the step: the start (the rung climb after a restart), the attempts, the rounds of each attempt, and
        // parking a step whose rounds are used up.
        public async Task<bool> RunAsync()
        {
            // The restart landed after the last round of a rung and before the climb was written down: the climb is made now.
            _gaveUp = await _runner.ClimbSpentRungOnRestartAsync(_plan, _step, _firstAttempt, _ladder, _routing, _hub, _hubAllowed, _cancellationToken);

            for (int attempt = _firstAttempt; attempt <= PlanRunner.MaxAttemptsPerStep && !_gaveUp; attempt++)
            {
                StartAttempt();
                while (!_chat.Over)
                {
                    RoundResult result = StopForRunLimits(attempt);
                    if (result == RoundResult.Continue)
                    {
                        result = await RunRoundAsync(attempt);
                    }

                    if (result != RoundResult.Continue)
                    {
                        return result == RoundResult.StepDone;
                    }
                }

                if (_gaveUp)
                {
                    break;
                }
            }

            _runner.ParkExhaustedStep(_plan, _step, _ladder.RoundsTotal, _best, _lastUnverified, _lastReviewFailed, _lastCheckOutput);
            return false;
        }

        // Opens the attempt's conversation (or keeps the one a restart continues) and resets the attempt's counters.
        private void StartAttempt()
        {
            IStepSession conversation = _chat.Session ??= OpenSessionFor(_step);
            if (!conversation.HasHistory)
            {
                _chat.Workspace = null;
            }

            // A new attempt starts with its conversation open and no rounds left uncharged (see StepConversation).
            _chat.Over = false;
            _chat.UnchargedRounds = 0;
        }

        // Opens the session a step's rounds run in: the test-first tests step writes its tests in the tests role; every other step,
        // including a tests-kind step with test-first off, uses the default role.
        private IStepSession OpenSessionFor(PlanStep step) =>
            _runner._options.IsTestFirstTestsStep(step) ? _runner._agent.OpenSession(PlanRunnerToolPolicy.TestWriterRole) : _runner._agent.OpenSession();

        // The conversation the rounds run in: StartAttempt opens it, and it is replaced only where a round says so.
        private IStepSession Conversation => _chat.Session!;

        // Stops the step before a round starts when the plan's run deadline or the step's clock has run out.
        private RoundResult StopForRunLimits(int attempt)
        {
            if (_plan.RunDeadlineUtc is { } deadline && _runner._clock.UtcNow() >= deadline)
            {
                _runner._parking.BlockForDeadline(_plan, _step, attempt, _deferPlanBlock);
                return RoundResult.StepStopped;
            }

            if (_worked >= _runner._options.StepClock)
            {
                _runner._parking.ParkForStepClock(_plan, _step, attempt, _worked, _best);
                return RoundResult.StepStopped;
            }

            return RoundResult.Continue;
        }

        // One round: the conversation and the message, the model call, then either the no-verdict path or the check, the judgement,
        // a failed check, the charge to the rung, the ruling and the next move. The activity covers the whole round.
        private async Task<RoundResult> RunRoundAsync(int attempt)
        {
            // The tier and the round number are read here, before the round can move the ladder or change the step.
            string tier = _step.Tier;
            int round = _ladder.Round;
            RoundMessage message = ChooseConversation(round);
            _handover = null;
            var start = new RoundStart(attempt, tier, round, message.Rewrite, _runner._clock.UtcNow());
            using Activity? roundActivity = FleetTelemetry.StartPlanRound(_plan.Id, _step.Id, attempt, round, _ladder.Rung,
                _routing.WorkspaceOverride ?? _chat.Workspace ?? _step.Machine, _routing.ModelOverride);
            ModelAttemptResult model = await AskModelAsync(start, message, roundActivity);
            if (!model.ShouldVerify)
            {
                return await HandleNoVerdictAsync(start, model);
            }

            RoundCheck check = await RunCheckAsync(start, model);
            if (check.Checked.ParkReason is not null)
            {
                _runner._parking.ParkForCheck(_plan, _step, check.Checked.ParkReason);
                return RoundResult.StepStopped;
            }

            JudgedRound judged = await JudgeRoundAsync(start, model, check);
            if (judged.Result.Done)
            {
                _runner.RecordPassedStep(_plan, _step, attempt, tier, model, _ladder.Rung, start.Round, judged.Result, check.IsFinal,
                    check.Checked.TimedOut, check.Checked.Seconds, judged.Verification);
                return RoundResult.StepDone;
            }

            if (await HandleFailedCheckAsync(start, model, judged) is { } endedEarly)
            {
                return endedEarly;
            }

            ChargeRound(start, judged);
            await RuleOnRoundAsync(start, model, judged);
            await NextMoveAsync(start, model, judged);
            return RoundResult.Continue;
        }
    }
}
