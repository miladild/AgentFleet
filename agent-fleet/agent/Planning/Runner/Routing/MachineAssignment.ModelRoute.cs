namespace AgentFleet;

/// <summary>Moves a step to another model when its machine fails: a same-tier text machine, then the hub model.</summary>
internal sealed partial class MachineAssignment
{
    /// <summary>
    /// Moves a failed model to another machine: a ready same-tier text machine first, then the hub model when the plan allows
    /// hub rescue and the hub answers a small inference probe. Returns the new model, or null when none can take the step.
    /// </summary>
    internal async Task<string?> RouteFailedModelAsync(FailedAttempt failed, CancellationToken cancellationToken, IReadOnlySet<string>? recentlyFailed = null)
    {
        (string? alternate, string detail) = await SelectRetryMachineAsync(failed.Attempt.Plan, failed.Attempt.Step, failed.Attempt.Tier, cancellationToken, modelRoute: true);
        if (alternate is not null && recentlyFailed?.Contains(alternate) == true)
        {
            alternate = null;
        }

        if (alternate is not null)
        {
            RecordModelRecoveryRoute(failed, alternate, $"Model recovery moved from {failed.FailedNodeName} to {alternate}. {detail}");
            return alternate;
        }

        return await HubRescueAsync(failed, cancellationToken, recentlyFailed);
    }

    private async Task<string?> HubRescueAsync(FailedAttempt failed, CancellationToken cancellationToken, IReadOnlySet<string>? recentlyFailed)
    {
        if (_services.Fleet is null || _services.Health is null)
        {
            return null;
        }

        FleetNodeDefinition? hub = _services.Fleet.Nodes.SingleOrDefault(node => node.Fallback);
        if (hub is null || string.Equals(hub.Name, failed.FailedModel, StringComparison.OrdinalIgnoreCase) || recentlyFailed?.Contains(hub.Name) == true)
        {
            return null;
        }

        if (!_services.AllowsHubRescue(failed.Attempt.Plan, failed.Attempt.Step))
        {
            if (_services.HubModeDeclineReason(failed.Attempt.Plan, failed.Attempt.Step) is { } reason)
            {
                _logger.LogInformation("Plan {PlanId} step {StepId}: {Reason}", failed.Attempt.Plan.Id, failed.Attempt.Step.Id, reason);
            }

            return null;
        }

        if (!await HubIsReadyAsync(failed.Attempt.Plan, failed.Attempt.Step, hub.Name, cancellationToken))
        {
            return null;
        }

        string hubDetail = $"Model recovery moved from {failed.FailedNodeName} to {hub.Name}. No ready same-tier model alternate was available; recovery scope allows the hub model and inference is ready. The worker workspace remains on {failed.Workspace ?? "the selected worker"}.";
        RecordModelRecoveryRoute(failed, hub.Name, hubDetail);
        return hub.Name;
    }

    private async Task<bool> HubIsReadyAsync(PlanRecord plan, PlanStep step, string hubName, CancellationToken cancellationToken)
    {
        try
        {
            NodeHealthSnapshot health = await _services.Health!.GetNodeAsync(hubName, cancellationToken,
                forceProbe: true, forceInferenceProbe: true);
            return health.Ready;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Could not check hub model {Machine} for plan {PlanId} step {StepId}.", hubName, plan.Id, step.Id);
            return false;
        }
    }

    private void RecordModelRecoveryRoute(FailedAttempt failed, string? model, string detail) =>
        _store.AddEvent(failed.Attempt.Plan.Id,
            RunEvents.ForStep(failed.Attempt.Step.Id, failed.Attempt.Number, failed.Attempt.Tier, RunEventKind.RecoveryRouted, detail)
                with { Node = model, ModelNode = model, WorkspaceNode = failed.Workspace });
}
