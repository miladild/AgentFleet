using System.Diagnostics;

namespace AgentFleet;

/// <summary>
/// The first half of a round: the conversation it runs in, its message, and the model call that does the work.
/// </summary>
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
                _chat.Session = _chat.RewriteSession = Agent.OpenSession(PlanRunnerToolPolicy.FileRewriteRole);
                _chat.Workspace = null;
            }

            (string? repairMessage, string? brief, bool briefHasPacket) = ComposeRoundMessage(rewrite, round, answering);
            return new RoundMessage(rewrite, repairMessage, brief, briefHasPacket);
        }

        /// <summary>
        /// Asks the model for the round, under the round's telemetry activity: the activity gets the nodes that answered, a dispute
        /// is recorded, and the workspace the model answered on is kept for the conversation.
        /// </summary>
        private async Task<ModelAttemptResult> AskModelAsync(RoundStart start, RoundMessage message, Activity? roundActivity)
        {
            bool continuing = message.RepairMessage is not null;
            var request = new AttemptRequest(_plan, _step, start.Attempt, _lastFailure, start.Tier, ParallelGroup: false,
                WorkspaceOverride: _routing.WorkspaceOverride ?? (continuing ? _chat.Workspace : null), ModelMachineOverride: _routing.ModelOverride,
                Round: new RoundContext(Conversation, _ladder.Rung, start.Round, message.RepairMessage, message.Brief, message.BriefHasPacket,
                    start.Rewrite, _verifyOnly),
                Limit: _runner.LimitFor(_plan, _worked));
            ModelAttemptResult model = await ModelAttempts.RunAsync(request, _cancellationToken);
            roundActivity?.SetTag("fleet.model_node", model.ModelNode);
            roundActivity?.SetTag("fleet.workspace_node", model.Machine);
            if (Options.TestFirst == TestFirstMode.On && !Options.IsTestFirstTestsStep(_step) && model.Dispute is { } dispute)
                TestRulings.RecordDispute(new LadderRound(new StepAttemptSite(_plan, _step, start.Attempt, start.Tier, model), _ladder.Rung, start.Round),
                    dispute);
            if (model.Machine is not null)
            {
                _chat.Workspace = model.Machine;
            }

            return model;
        }
    }
}
