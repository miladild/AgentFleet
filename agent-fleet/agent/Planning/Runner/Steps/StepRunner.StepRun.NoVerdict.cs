namespace AgentFleet;

// The round in which the model gave no verdict: its call failed or its workspace could not be staged before any check ran.
internal sealed partial class StepRunner
{
    private sealed partial class StepRun
    {
        /// <summary>
        /// A round with no verdict: a workspace that could not be staged, an environment problem, a failed call (another machine or
        /// a wait, without using an attempt), or a failure that costs a round. The round never reaches the check.
        /// </summary>
        private async Task<RoundResult> HandleNoVerdictAsync(RoundStart start, ModelAttemptResult model)
        {
            model.Workspace?.Dispose();
            WorkChange failedAttemptChange = await _tools.ChangedFilesSinceAsync(_plan, model.WorkBefore, _cancellationToken);
            RoundOutcome failedRound = await _rounds.RecordClassifiedAsync(_plan, _step, start.Attempt, model,
                new RoundReport(model.Failure ?? string.Empty, false, failedAttemptChange.Files, new RoundPosition(_ladder.Rung, null, null)));
            FailureClass roundClass = failedRound.Class;
            if (model.WorkspaceFailure is { } workspaceFailure)
            {
                (bool goesOn, _plan, _step) = await _runner.RecoverFailedStagingAsync(_plan, _step, start.Attempt, start.Tier, model, workspaceFailure,
                    _routing, Conversation, _ladder.Rung, start.Round, _cancellationToken);
                return goesOn ? RoundResult.Continue : RoundResult.StepStopped;
            }

            if (roundClass == FailureClass.Environment)
            {
                _parking.ParkForEnvironment(_plan, _step, start.Attempt, start.Tier, model.ModelNode, model.Failure ?? "The model route failed with an environment error.",
                    "the selected model machine has a permission, security, or runtime problem");
                return RoundResult.StepStopped;
            }

            if (roundClass is FailureClass.Infra or FailureClass.Unknown)
            {
                // The next message is about the check's output; a failed call only gives the failure to speak of
                // when there is nothing better, as for a first message that never reached a model.
                if (!Conversation.HasHistory && string.IsNullOrWhiteSpace(_lastFailure))
                {
                    _lastFailure = model.Failure;
                }

                if (!await _runner.RecoverFailedCallAsync(_plan, _step, start.Attempt, start.Tier, model, roundClass, _routing, Conversation,
                        _ladder.Rung, start.Round, _cancellationToken))
                {
                    return RoundResult.StepStopped;
                }

                return RoundResult.Continue;
            }

            // A failure that is neither a machine nor an environment problem and gave no verdict: it costs a round.
            if (!Conversation.HasHistory && string.IsNullOrWhiteSpace(_lastFailure))
            {
                _lastFailure = model.Failure;
            }

            _ladder.RoundsInRung++;
            _ladder.RoundsTotal++;
            RepairDecision failedDecision = RepairLadder.Decide(_ladder.Rung, _ladder.RoundsInRung, _runner.RoundsAllowed(start.Rewrite), noChange: false, string.Empty,
                _runner.HubRungAvailable(_step, _hub, _hubAllowed, model.ModelNode));
            if (failedDecision.Move != RepairMove.NextRound)
            {
                (_ladder.Rung, _ladder.RoundsInRung, _routing.ModelOverride, _chat.Over, _gaveUp, _handover) = await _runner.MoveAsync(
                    _plan, _step, failedDecision, _ladder.Rung, start.Attempt, start.Tier, model, _routing.ModelOverride, _routing.WorkspaceOverride, _hub,
                    _hubAllowed, _cancellationToken);
                if (_chat.Over) _chat.Session = null;
            }

            return RoundResult.Continue;
        }
    }
}
