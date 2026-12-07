namespace AgentFleet;

/// <summary>
/// Bringing a model attempt's changes to the hub, and giving the worker the same files back. The work is in WorkPublisher.
/// </summary>
internal sealed partial class ModelAttemptRunner
{
    private sealed partial class AttemptRun
    {
        // Publishes the attempt's work through the publisher the attempts share, handing it what this attempt knows.
        private Task<ModelAttemptResult> PublishAttemptWorkAsync(ModelAttemptResult result) =>
            _publisher.PublishAsync(
                new AttemptPublishRequest(_plan, _step, _attempt, _tier, _stage.Work, _stage.Worker, _machine, _modelMachine, () => _services.Journal?.ActualNode),
                result,
                _cancellationToken);
    }
}
