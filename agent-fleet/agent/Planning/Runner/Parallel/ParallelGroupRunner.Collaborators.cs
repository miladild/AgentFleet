namespace AgentFleet;

/// <summary>
/// The collaborators the parallel-group runner is built from, grouped by what they do together. The plan runner passes each group
/// as one record, so the runner's constructor stays short.
/// </summary>
internal sealed partial class ParallelGroupRunner
{
    /// <summary>The runners one step of a group goes through: the step runner for checks and rounds, the attempt runner for model calls.</summary>
    internal sealed record ParallelGroupStepRunners(StepRunner StepRunner, ModelAttemptRunner ModelAttempts);

    /// <summary>The records and bookkeeping a group's steps write to and read from while they run.</summary>
    internal sealed record ParallelGroupSupport(
        StepStartingState StartingState,
        MachineAssignment Machines,
        RoundRecorder Rounds,
        StepParking Parking,
        PlanRunContexts Contexts,
        StepBaselines Baselines);
}
