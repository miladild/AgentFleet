namespace AgentFleet.Tests;

public sealed class LabJobGateTests
{
    [Fact]
    public void A_second_job_gets_no_lease_while_the_first_holds_the_gate()
    {
        var gate = new LabJobGate();
        using LabJobLease? first = gate.TryAcquire("comparison");

        Assert.NotNull(first);
        Assert.Equal("comparison", gate.HeldBy);
        Assert.Null(gate.TryAcquire("training"));
    }

    [Fact]
    public void Disposing_the_lease_frees_the_gate_and_a_second_dispose_frees_nothing_more()
    {
        var gate = new LabJobGate();
        LabJobLease first = gate.TryAcquire("comparison")!;
        first.Dispose();
        LabJobLease? second = gate.TryAcquire("training");
        Assert.NotNull(second);

        first.Dispose();

        Assert.Equal("training", gate.HeldBy);
        second.Dispose();
        Assert.Null(gate.HeldBy);
    }

    [Fact]
    public void A_watched_job_that_runs_keeps_lab_jobs_out_and_the_refusal_names_it()
    {
        var gate = new LabJobGate();
        bool updating = true;
        gate.Watch(LabJobGate.OllamaUpdate, () => updating);

        Assert.Null(gate.TryAcquire(ModelLabTrainingService.JobKind));
        Assert.Equal("An Ollama update is running. Wait for it to finish or stop it.", gate.Refusal());

        updating = false;
        using LabJobLease? lease = gate.TryAcquire(ModelLabTrainingService.JobKind);
        Assert.NotNull(lease);
    }

    [Fact]
    public void Running_answers_only_for_the_kinds_asked_about()
    {
        var gate = new LabJobGate();
        bool measuring = false;
        gate.Watch(LabJobGate.FitMeasurement, () => measuring);
        using LabJobLease? lease = gate.TryAcquire(ModelLabComparisonService.JobKind);
        measuring = true;

        Assert.Equal("A model comparison", gate.Running(ModelLabComparisonService.JobKind, ModelLabTrainingService.JobKind));
        Assert.Equal("A context-fit measurement", gate.Running(LabJobGate.FitMeasurement));
        Assert.Null(gate.Running(ModelLabTrainingService.JobKind, LabJobGate.OllamaUpdate));
    }
}
