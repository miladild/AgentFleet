using System.Diagnostics;

namespace AgentFleet;

// The first half of a round: the conversation it runs in and its message, and the model call that does the work.
internal sealed partial class StepRunner
{
    private sealed partial class StepRun
    {
        /// <summary>
        /// Chooses the conversation a round runs in and composes its message: a whole-file rewrite gets a conversation of its own, and
        /// a conversation that was one of those ends after it.
        /// </summary>
        private RoundMessage ChooseConversation(int round)
        {
            // The machine that will answer, as far as it is known yet: what is sent to it is sized to its window.
            string? answering = _routing.ModelOverride ?? _routing.WorkspaceOverride ?? _chat.Workspace ?? _step.Machine;
            // A stuck step on small files starts afresh by asking for the files whole, one conversation for each round.
            bool rewrite = _lastFailure is not null && _runner.Rewrites(_plan, _step, _ladder.Rung, answering);
            // A conversation asked for whole files has no tools, so any other round after it starts a new one.
            if (!rewrite && _chat.RewriteSession is not null && ReferenceEquals(Conversation, _chat.RewriteSession))
            {
                _chat.Session = OpenSessionFor(_step);
                _chat.Workspace = null;
            }

            if (rewrite)
            {
                _chat.Session = _chat.RewriteSession = _runner._agent.OpenSession(PlanRunnerToolPolicy.FileRewriteRole);
                _chat.Workspace = null;
            }

            (string? repairMessage, string? brief, bool briefHasPacket) = _runner.ComposeRoundMessage(_plan, _step, rewrite, Conversation, _lastFailure,
                round, _lastRound, _handover, _rollback, answering);
            return new RoundMessage(rewrite, repairMessage, brief, briefHasPacket);
        }

        /// <summary>
        /// Asks the model for the round, under the round's telemetry activity: the activity gets the nodes that answered, a dispute
        /// is recorded, and the workspace the model answered on is kept for the conversation.
        /// </summary>
        private async Task<ModelAttemptResult> AskModelAsync(RoundStart start, RoundMessage message, Activity? roundActivity)
        {
            bool continuing = message.RepairMessage is not null;
            ModelAttemptResult model = await _runner._modelAttempts.RunAsync(
                _plan, _step, start.Attempt, _lastFailure, start.Tier, parallelGroup: false, cancellationToken: _cancellationToken,
                workspaceOverride: _routing.WorkspaceOverride ?? (continuing ? _chat.Workspace : null), modelMachineOverride: _routing.ModelOverride,
                round: new RoundContext(Conversation, _ladder.Rung, start.Round, message.RepairMessage, message.Brief, message.BriefHasPacket,
                    start.Rewrite, _verifyOnly),
                limit: _runner.LimitFor(_plan, _worked));
            roundActivity?.SetTag("fleet.model_node", model.ModelNode);
            roundActivity?.SetTag("fleet.workspace_node", model.Machine);
            if (_runner._options.TestFirst == TestFirstMode.On && !_runner._options.IsTestFirstTestsStep(_step) && model.Dispute is { } dispute)
                _runner._testRulings.RecordDispute(_plan, _step, start.Attempt, start.Tier, model, _ladder.Rung, start.Round, dispute);
            if (model.Machine is not null)
            {
                _chat.Workspace = model.Machine;
            }

            return model;
        }
    }
}
