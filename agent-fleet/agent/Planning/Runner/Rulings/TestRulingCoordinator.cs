using System.Text.Encodings.Web;
using System.Text.Json;

namespace AgentFleet;

/// <summary>
/// What a ruling changed for the step: a note for the next round's feedback, and whether a frozen test was corrected (which
/// gives the step's rung its rounds back).
/// </summary>
/// <param name="Note">The note for the next round's feedback, or null when the ruling leaves none.</param>
/// <param name="TestCorrected">A frozen test was corrected, which gives the step's rung its rounds back.</param>
/// <param name="PassesNow">The corrected test passes the step's check, so no model round is needed to say so.</param>
internal sealed record TestRulingOutcome(string? Note, bool TestCorrected, bool PassesNow = false);

/// <summary>
/// A step's model may say that a frozen test is wrong (dispute_test). When the failing check shows only frozen tests fail, an
/// independent model rules on it. A correction is written to the hub copy only when TestRuling.Guard accepts it, and every
/// ruling is logged with both hashes. A ruling that cannot be obtained changes nothing and never blocks the step.
/// </summary>
internal sealed partial class TestRulingCoordinator
{
    private readonly IFrozenTestRunStore _store;
    private readonly PlanStepRunner _commands;
    private readonly IStepAgent _agent;
    private readonly ILogger _logger;
    private readonly PlanRunnerOptions _options;
    private readonly PlanRunnerServices _services;
    private readonly StepBaselines _baselines;
    // Chooses the reviewer machine and the files a ruler is shown (see IndependentReviewers).
    private readonly IndependentReviewers _reviewers;

    /// <summary>
    /// The test rulings of one runner. They read and write the store, ask the agent, and run the step's check through the plan tools.
    /// The runner's core collaborators, step baselines and independent reviewers are passed in, so the rulings can be read and
    /// debugged on their own.
    /// </summary>
    internal TestRulingCoordinator(PlanRunnerCore core, StepBaselines baselines, IndependentReviewers reviewers)
    {
        _store = core.Store;
        _commands = core.Tools.Commands;
        _agent = core.Agent;
        _logger = core.Logger;
        _options = core.Options;
        _services = core.Services;
        _baselines = baselines;
        _reviewers = reviewers;
    }

    private const string TestWrongClass = nameof(TestRulingKind.TestWrong);
    private const string CodeWrongClass = nameof(TestRulingKind.CodeWrong);
    private const string NoVerdictClass = nameof(TestRulingKind.NoVerdict);
    private const string RefusedClass = "Refused";
    // A correction that was written, checked at once, and put back because it did not help.
    private const string UndoneClass = "Undone";
    private static readonly TestRulingOutcome NoRuling = new(null, false);

    private static readonly JsonSerializerOptions RulingJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// Writes the run-log line for a frozen test the step disputed: the tests it names and the reason it gives.
    /// </summary>
    internal void RecordDispute(LadderRound round, TestDisputeCall dispute)
    {
        StepEventScope at = round.Scope;
        _store.AddEvent(at.PlanId, at.Event(RunEventKind.TestDisputed, RunText.Cut($"Tests: {dispute.Tests}. Reason: {dispute.Reason}", 1000)));
    }

    private void RecordRuling(StepEventScope at, string verdict, string detail, string? node = null) =>
        _store.AddEvent(at.PlanId, at.Event(RunEventKind.TestRuling, RunText.Cut(detail, FleetPlanStore.MaxRulingDetailCharacters))
            with { Node = node ?? at.Node, FailureClass = verdict });

    /// <summary>
    /// Has an independent model rule on a test, when the round calls for it: a frozen test the step disputed, or the
    /// step's own tests after rounds failing only on them. Then keeps or drops the note that leads later failures.
    /// </summary>
    internal async Task<(TestRulingOutcome Ruling, PlanRecord Plan)> ArbitrateRoundAsync(StepRulings rulings, LadderRound round,
        IReadOnlyList<string> changedFiles, StepCompletion result, CancellationToken cancellationToken)
    {
        string checkText = result.Output ?? result.Message;
        var context = new RulingRound(round.Site.Plan, round.Site.Step, round.Site.Model, round.Scope, changedFiles, checkText);
        (TestRulingOutcome ruling, PlanRecord plan) = await RuleOnDisputeIfAnyAsync(context, cancellationToken);
        if (ruling.Note is null)
        {
            (ruling, plan) = await RuleOnFailingOwnTestsAsync(rulings, context with { Plan = plan }, cancellationToken);
        }

        KeepOrDropNote(rulings, ruling, context.At, checkText);
        return (ruling, plan);
    }

    // A disputed frozen test is ruled on only when the step's model disputed one. The plan is read again afterwards, because a
    // correction changes the hub copy.
    private async Task<(TestRulingOutcome Ruling, PlanRecord Plan)> RuleOnDisputeIfAnyAsync(RulingRound round, CancellationToken cancellationToken)
    {
        if (_options.TestFirst != TestFirstMode.On || round.Model.Dispute is null)
        {
            return (NoRuling, round.Plan);
        }

        TestRulingOutcome ruling = await RuleOnDisputeAsync(round, cancellationToken);
        return (ruling, _store.Get(round.Plan.Id) ?? round.Plan);
    }

    // A test the step wrote itself may be the wrong side: after rounds in a row failing only on such tests, an
    // independent model rules on it. A test-first tests step only writes tests: its tests fail until the code exists, so it is left alone.
    private async Task<(TestRulingOutcome Ruling, PlanRecord Plan)> RuleOnFailingOwnTestsAsync(StepRulings rulings, RulingRound round,
        CancellationToken cancellationToken)
    {
        if (!_options.Harness.EnableArbiter || _options.IsTestFirstTestsStep(round.Step))
        {
            return (NoRuling, round.Plan);
        }

        IReadOnlyList<TestFileText> ownTests = ReadOwnTestFiles(round.Plan, round.Step);
        rulings.OwnTestRounds = OnlyOwnTestsFail(round.CheckOutput, ownTests) ? rulings.OwnTestRounds + 1 : 0;
        if (rulings.OwnTestRounds < _options.Harness.ArbiterAfterRounds)
        {
            return (NoRuling, round.Plan);
        }

        TestRulingOutcome ruling = await RuleOnOwnTestAsync(round, rulings.OwnTestRounds, ownTests, cancellationToken);
        rulings.OwnTestRounds = 0;
        return (ruling, _store.Get(round.Plan.Id) ?? round.Plan);
    }

    // A ruling that gives a note sets the note that leads the step's later failures. Without one, a note whose failure is gone is dropped.
    private void KeepOrDropNote(StepRulings rulings, TestRulingOutcome ruling, StepEventScope at, string checkText)
    {
        if (ruling.Note is not null)
        {
            rulings.Note = ruling.Note;
            rulings.FailureLine = RulingFailure.Line(checkText);
            return;
        }

        if (rulings.Note is null || RulingFailure.StillApplies(rulings.FailureLine, checkText))
        {
            return;
        }

        // The failure the ruling was made for is gone and the check fails with another error: the note would send the
        // worker after something that is not there (measured, 13 rounds). The ruling is not given again.
        RecordRulingDropped(at, rulings.FailureLine, RulingFailure.Line(checkText));
        rulings.Note = null;
        rulings.FailureLine = null;
    }
}
