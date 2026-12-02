namespace AgentFleet;

/// <summary>
/// Where a step stands on the repair ladder while its loop runs: the current rung, the rounds spent on that rung and the rounds
/// spent in all. The step's limits are checked against these counts.
/// </summary>
internal sealed partial class StepRunner
{
    /// <summary>The rung and round counters of one step, moved as the step climbs the ladder and as rounds are charged to it.</summary>
    private sealed class StepLadder(RepairPosition position)
    {
        public int Rung { get; set; } = position.Rung;

        public int RoundsInRung { get; set; } = position.RoundsInRung;

        public int RoundsTotal { get; set; } = position.RoundsTotal;

        /// <summary>The number of the round that runs next on the current rung.</summary>
        public int Round => RoundsInRung + 1;
    }

    private sealed partial class StepRun
    {
        /// <summary>
        /// A restart that landed after the last round of a rung and before the climb was written down: the climb is made now.
        /// Returns true when the ladder gives up on the step.
        /// </summary>
        private async Task<bool> ClimbSpentRungOnRestartAsync()
        {
            int restartRounds = _runner.RoundsAllowed(_runner.Rewrites(_plan, _step, _ladder.Rung, _routing.ModelOverride ?? _routing.WorkspaceOverride ?? _step.Machine));
            if (_ladder.RoundsInRung < restartRounds) return false;

            RepairDecision spent = RepairLadder.Decide(_ladder.Rung, _ladder.RoundsInRung, restartRounds, new RoundNoChange(false, string.Empty), hubRungAvailable: false);
            if (spent.Move == RepairMove.GiveUp) return true;

            _routing.ModelOverride = await ClimbAsync(spent, _firstAttempt, _step.Tier, _routing.WorkspaceOverride, null);
            _ladder.Rung = spent.ToRung;
            _ladder.RoundsInRung = 0;
            return false;
        }

        /// <summary>
        /// Acts on a ladder decision that is not "another round": climbs to rung 2 (the same conversation on the hub) or rung 3
        /// (a fresh conversation), or gives up. The hub is only used when recovery scope and Hub mode allow it and its inference
        /// answers right now; otherwise rung 3 is a fresh conversation on the workers, and the reason says so. Sets the step's
        /// rung, its rounds in the rung, the model override, the conversation's end, the give-up and the handover.
        /// </summary>
        private async Task MoveAsync(RoundStart start, ModelAttemptResult model, RepairDecision decision)
        {
            if (decision.Move == RepairMove.GiveUp)
            {
                _ladder.RoundsInRung = 0;
                _chat.Over = true;
                _gaveUp = true;
                _handover = null;
                return;
            }

            if (decision.Move == RepairMove.ContinueOnHub && !await _runner.HubReadyAsync(_hub!, _cancellationToken))
            {
                decision = new RepairDecision(RepairMove.FreshConversation, RepairLadder.FreshRung,
                    $"{decision.Why}; the hub did not answer a probe, so this stays on the workers");
            }

            string? newOverride = await ClimbAsync(decision, start.Attempt, start.Tier, _routing.WorkspaceOverride ?? model.Machine, model.ModelNode);
            string? handover = decision.Move == RepairMove.ContinueOnHub
                ? "A more capable model (the hub) has taken over this conversation because the earlier rounds did not get the check passing. Find the root cause first, then fix it."
                : null;
            _ladder.Rung = decision.ToRung;
            _ladder.RoundsInRung = 0;
            _routing.ModelOverride = newOverride;
            _chat.Over = decision.Move == RepairMove.FreshConversation;
            _gaveUp = false;
            _handover = handover;
        }

        // Writes the climb into the run log and returns the model machine the new rung uses. The rung it climbs from is the current one.
        private async Task<string?> ClimbAsync(RepairDecision decision, int attempt, string tier, string? workspace, string? currentModel)
        {
            string? modelOverride = _routing.ModelOverride;
            string? target = modelOverride;
            if (decision.Move == RepairMove.ContinueOnHub)
            {
                target = _hub;
            }
            else if (decision.Move == RepairMove.FreshConversation)
            {
                // Rung 3 uses the hub when the plan allows it and it answers; otherwise whatever machine routing gives.
                bool onHub = string.Equals(modelOverride, _hub, StringComparison.OrdinalIgnoreCase) && modelOverride is not null;
                if (_hubAllowed && _hub is not null && (onHub || await _runner.HubReadyAsync(_hub, _cancellationToken)))
                {
                    target = _hub;
                }
                else if (onHub)
                {
                    target = null;
                }
            }

            string where = target ?? currentModel ?? "the machine routing picks";
            string detail = $"Climbing from rung {_ladder.Rung} ({RepairLadder.Name(_ladder.Rung)}) to rung {decision.ToRung} ({RepairLadder.Name(decision.ToRung)}) on {where}: {decision.Why}.";
            if (_hub is not null && Services.HubModeDeclineReason(_plan, _step) is { } modeReason)
                detail += $" {modeReason}";
            Logger.LogInformation("Plan {PlanId} step {StepId}: {Detail}", _plan.Id, _step.Id, detail);
            Store.AddEvent(_plan.Id,
                RunEvents.ForStep(_step.Id, attempt, tier, RunEventKind.RungChanged, detail)
                    with { Node = target, ModelNode = target, WorkspaceNode = workspace, Rung = decision.ToRung });
            return target;
        }
    }
}
