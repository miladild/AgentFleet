using System.Diagnostics;

namespace AgentFleet;

/// <summary>
/// The loop of one step: its state, its attempts and its rounds. The phases of a round are in the other StepRunner.StepRun
/// files, so each phase can be read on its own.
/// </summary>
internal sealed partial class StepRunner
{
    /// <summary>
    /// The loop of one step. The values it carries from round to round are fields: the plan and the step (both change during the
    /// loop), the last failure, the ladder and the routing, the conversation and the rest of the step's state.
    /// A round is one method (RunRoundAsync) that calls one method per phase, in the order the phases happen.
    /// </summary>
    private sealed partial class StepRun
    {
        /// <summary>How a round ends: the step goes on in the same attempt, is done, or stopped (parked or blocked).</summary>
        private enum RoundResult { Continue, StepDone, StepStopped }

        // The step runner, for the methods it shares with the other step code (its methods, not its state), and the collaborators it holds.
        private readonly StepRunner _runner;
        private readonly StepRunCollaborators _collaborators;

        // Short names for the collaborators this class uses, each read once from the collaborators record.
        private IStepAgent Agent => _collaborators.Core.Agent;
        private HarnessOptions Harness => _collaborators.Core.Options.Harness;
        private StepAcceptance Acceptance => _collaborators.Verification.Acceptance;
        private StepBaselines Baselines => _collaborators.Records.Baselines;
        private StepChecks Checks => _collaborators.Verification.Checks;
        private PlanRunnerClock Clock => _collaborators.Core.Clock;
        private PlanRunContexts Contexts => _collaborators.Records.Contexts;
        private FrozenTestKeeper FrozenTests => _collaborators.Verification.FrozenTests;
        private ILogger Logger => _collaborators.Core.Logger;
        private MachineAssignment Machines => _collaborators.Attempts.Machines;
        private ModelAttemptRunner ModelAttempts => _collaborators.Attempts.ModelAttempts;
        private PlanRunnerOptions Options => _collaborators.Core.Options;
        private RunLimits Limits => _collaborators.Core.Limits;
        private StepParking Parking => _collaborators.Records.Parking;
        private RoundRecorder Rounds => _collaborators.Records.Rounds;
        private PlanRunnerServices Services => _collaborators.Core.Services;
        private StepStartingState StartingState => _collaborators.Records.StartingState;
        private IStepRoundRunStore Store => _collaborators.Core.Store;
        private StuckStepLog StuckLog => _collaborators.Attempts.StuckLog;
        private PlanWorkSnapshots Snapshots => _collaborators.Core.Tools.Snapshots;
        private PlanStepCompletion Completion => _collaborators.Core.Tools.Completion;
        private StepCheckVerdict CheckVerdict => _checkVerdict ??= new StepCheckVerdict(Options, Baselines, Snapshots, FrozenTests,
            _collaborators.Verification.Unverified);
        private ExhaustedStepParking ExhaustedParking => _exhaustedParking ??= new ExhaustedStepParking(Parking, FrozenTests, Store);
        private StepCheckVerdict? _checkVerdict;
        private ExhaustedStepParking? _exhaustedParking;
        private readonly CancellationToken _cancellationToken;
        private readonly bool _deferPlanBlock;
        private readonly int _firstAttempt;
        private readonly StepConversation _chat;
        private readonly StepRouting _routing;
        private readonly StepLadder _ladder;
        private readonly string? _hub;
        private readonly bool _hubAllowed;
        // The workers have used up their tries and the hub writes the step for one attempt (see StepParking.TryHubLastTry).
        private readonly bool _hubLastTry;
        // The hub's model writes this heavy step from the start, while its files stay on a worker (see plan.heavyStepsOnHub).
        private bool _hubWrites;
        // How the workers left the step, and the files as they were then. A last try that leaves the step worse goes back to them.
        private readonly (PlanRunEvent Round, string Output)? _workersEnd;
        private WorkSnapshot? _workersFiles;
        // How often the step moved off a worker whose toolchain cannot run the check.
        private int _toolchainMoves;

        private PlanRecord _plan;
        private PlanStep _step;
        private string? _lastFailure;
        private int? _bestFailing;
        private TimeSpan _worked;
        private RoundOutcome? _lastRound;
        private string? _lastCheckOutput;
        private string? _lastUnverified;
        private bool _lastReviewFailed;
        private string? _handover;
        private StepCheckpoint? _best;
        private RollbackNote? _rollback;
        private bool _gaveUp;

        // How often each known failure hint was already given to this step (see KnownFailureHints).
        private readonly Dictionary<string, int> _hintsGiven = [];

        /// <summary>The values a round captures before it asks the model. The tier and the number are read before the ladder or the step can change.</summary>
        private sealed record RoundStart(int Attempt, string Tier, int Round, DateTimeOffset StartedAt);

        /// <summary>The message a round is sent (null when the conversation is told the whole task), and the brief of a fresh conversation.</summary>
        private sealed record RoundMessage(string? RepairMessage, string? Brief, bool BriefHasPacket);

        /// <summary>Reads the state the step starts with: its earlier rounds since its last retry, its rung and the hub.</summary>
        public StepRun(StepRunner runner, PlanRecord plan, PlanStep step, CancellationToken cancellationToken, StepStart start)
        {
            _runner = runner;
            _collaborators = runner._collaborators;
            _plan = plan;
            _step = step;
            _cancellationToken = cancellationToken;
            _firstAttempt = start.FirstAttempt;
            _deferPlanBlock = start.DeferPlanBlock;
            _lastFailure = start.PreviousFailure;

            PlanRunEvent[] earlierEvents = Store.StepEventsSinceRetry(plan.Id, step.Id);
            _routing = new StepRouting(start.Placement.ModelOverride, start.Placement.WorkspaceOverride,
                earlierEvents.Count(runEvent => runEvent.Kind == RunEventKind.Waiting));
            _ladder = new StepLadder(RepairLadder.PositionFrom(earlierEvents));
            _bestFailing = RepairLadder.BestFailing(earlierEvents);
            _worked = TimeSpan.FromSeconds(earlierEvents
                .Where(runEvent => runEvent.Kind == RunEventKind.RoundClassified).Sum(runEvent => runEvent.DurationSeconds ?? 0));
            _hub = Services.Fleet?.Nodes.SingleOrDefault(node => node.Fallback)?.Name;
            _hubAllowed = _hub is not null && Services.AllowsHubRescue(plan, step);

            // A restart loses the open conversation, but not the rung: a step that had climbed to the hub stays on it.
            if (_routing.ModelOverride is null && _ladder.Rung >= RepairLadder.HubRung && _hubAllowed)
            {
                _routing.ModelOverride = _hub;
            }

            // The hub's last try starts on the last rung, so it is one conversation with the rounds of one rung. The run log says that
            // the step is in it, so a restart goes on with the same try.
            _hubLastTry = _hub is not null && PlanRecoveryScope.AllowsHubRescue(plan, step) && StepPass.InHubLastTry(Store.Get(plan.Id) ?? plan, step.Id);
            if (_hubLastTry)
            {
                _routing.ModelOverride = _hub;
                _ladder.Rung = RepairLadder.FreshRung;
                // After a restart in the try, the files may hold work of the hub that no check has judged.
                if (!earlierEvents.Any(runEvent => runEvent.Kind == RunEventKind.AttemptStarted))
                {
                    _workersEnd = StepPass.Of(Store.Get(plan.Id) ?? plan, step.Id)[^2].EndRound;
                }
            }

            _chat = new StepConversation(start.ContinuingSession);
        }

        // The rounds of the step: the start (the rung climb after a restart), the attempts, the rounds of each attempt, and
        // parking a step whose rounds are used up.
        public async Task<bool> RunAsync()
        {
            // The restart landed after the last round of a rung and before the climb was written down: the climb is made now.
            _gaveUp = await ClimbSpentRungOnRestartAsync();

            if (_hubLastTry && !_gaveUp && await Machines.UnavailableReasonAsync(_hub!, _cancellationToken) is { } unavailable)
            {
                Parking.ParkForHubUnavailable(_plan, _step, unavailable);
                return false;
            }

            if (!_gaveUp && _routing.ModelOverride is null && await Machines.HubForHeavyStepAsync(_plan, _step, _cancellationToken) is { } writer)
            {
                _routing.ModelOverride = writer;
                _hubWrites = true;
            }

            for (int attempt = _firstAttempt; attempt <= LastAttempt && !_gaveUp; attempt++)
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

            ParkExhaustedStep();
            return false;
        }

        // The hub's last try is one attempt, and one more for each worker that could not run its check; the workers get as many as the limits say.
        private int LastAttempt => _hubLastTry
            ? _firstAttempt + Math.Min(_toolchainMoves, Limits.AttemptsPerStep - 1)
            : Limits.AttemptsPerStep;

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
            Options.IsTestFirstTestsStep(step) ? Agent.OpenSession(PlanRunnerToolPolicy.TestWriterRole) : Agent.OpenSession();

        // The conversation the rounds run in: StartAttempt opens it, and it is replaced only where a round says so.
        private IStepSession Conversation => _chat.Session!;

        // Where the round stands now, for the methods that take a round's position as one value.
        private LadderRound At(RoundStart start, ModelAttemptResult model) =>
            new(new StepAttemptSite(_plan, _step, start.Attempt, start.Tier, model), _ladder.Rung, start.Round);

        // Stops the step before a round starts when the plan's run deadline or the step's clock has run out.
        private RoundResult StopForRunLimits(int attempt)
        {
            if (_plan.RunDeadlineUtc is { } deadline && Clock.UtcNow() >= deadline)
            {
                Parking.BlockForDeadline(_plan, _step, attempt, _deferPlanBlock);
                return RoundResult.StepStopped;
            }

            if (_worked >= Limits.StepClock)
            {
                Parking.ParkForStepClock(_plan, _step, attempt, _worked, _best);
                return RoundResult.StepStopped;
            }

            return RoundResult.Continue;
        }

        // One round: the conversation and the message, the model call, then either the no-verdict path or the check, the judgement,
        // a failed check, the charge to the rung and the next move. The activity covers the whole round.
        private async Task<RoundResult> RunRoundAsync(int attempt)
        {
            // The tier and the round number are read here, before the round can move the ladder or change the step.
            string tier = _step.Tier;
            int round = _ladder.Round;
            RoundMessage message = ChooseConversation(round);
            _handover = null;
            var start = new RoundStart(attempt, tier, round, Clock.UtcNow());
            using Activity? roundActivity = FleetTelemetry.StartPlanRound(new PlanActivityTags(_plan.Id, _step.Id, attempt, round, _ladder.Rung,
                _routing.WorkspaceOverride ?? _chat.Workspace ?? _step.Machine, _routing.ModelOverride));
            ModelAttemptResult model = await AskModelAsync(start, message, roundActivity);
            _workersFiles ??= model.WorkBefore;
            if (!model.ShouldVerify)
            {
                return await HandleNoVerdictAsync(start, model);
            }

            RoundCheck check = await RunCheckAsync(start, model);
            if (check.Checked.ParkReason is not null)
            {
                Parking.ParkForCheck(_plan, _step, check.Checked.ParkReason);
                return RoundResult.StepStopped;
            }

            JudgedRound judged = await JudgeRoundAsync(start, model, check);
            if (judged.Result.Done)
            {
                RecordPassedStep(start, model, judged);
                return RoundResult.StepDone;
            }

            if (await HandleFailedCheckAsync(start, model, judged) is { } endedEarly)
            {
                return endedEarly;
            }

            ChargeRound(start, judged);
            if (await SendWrongTestsBackAsync(start, model, judged))
            {
                return RoundResult.StepStopped;
            }

            await NextMoveAsync(start, model, judged);
            return RoundResult.Continue;
        }
    }
}
