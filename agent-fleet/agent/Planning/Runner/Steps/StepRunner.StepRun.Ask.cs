using System.Diagnostics;

namespace AgentFleet;

/// <summary>
/// The first half of a round: the conversation it runs in, its message, and the model call that does the work.
/// </summary>
internal sealed partial class StepRunner
{
    private sealed partial class StepRun
    {
        /// <summary>Composes the message of a round for the conversation it runs in.</summary>
        private RoundMessage ChooseConversation(int round)
        {
            // The machine that will answer, as far as it is known yet: what is sent to it is sized to its window.
            string? answering = _routing.ModelOverride ?? _routing.WorkspaceOverride ?? _chat.Workspace ?? _step.Machine;
            (string? repairMessage, string? brief, bool briefHasPacket) = ComposeRoundMessage(round, answering);
            return new RoundMessage(repairMessage, brief, briefHasPacket);
        }

        /// <summary>
        /// Asks the model for the round, under the round's telemetry activity: the activity gets the nodes that answered, a dispute
        /// of a frozen test is written to the run log, and the workspace the model answered on is kept for the conversation.
        /// </summary>
        private async Task<ModelAttemptResult> AskModelAsync(RoundStart start, RoundMessage message, Activity? roundActivity)
        {
            bool continuing = message.RepairMessage is not null;
            var request = new AttemptRequest(_plan, _step, start.Attempt, _lastFailure, start.Tier, ParallelGroup: false,
                WorkspaceOverride: _routing.WorkspaceOverride ?? (continuing ? _chat.Workspace : null), ModelMachineOverride: _routing.ModelOverride,
                Round: new RoundContext(Conversation, _ladder.Rung, start.Round, message.RepairMessage, message.Brief, message.BriefHasPacket),
                Limit: _runner.LimitFor(_plan, _worked));
            ModelAttemptResult model = await ModelAttempts.RunAsync(request, _cancellationToken);
            roundActivity?.SetTag("fleet.model_node", model.ModelNode);
            roundActivity?.SetTag("fleet.workspace_node", model.Machine);
            if (Options.TestFirst == TestFirstMode.On && !Options.IsTestFirstTestsStep(_step) && model.Dispute is { } dispute)
                FrozenTests.RecordDispute(At(start, model).Scope, dispute);
            if (model.Machine is not null)
            {
                _chat.Workspace = model.Machine;
                _routing.NoWorkerSince = null;
            }

            return model;
        }
    }
}
