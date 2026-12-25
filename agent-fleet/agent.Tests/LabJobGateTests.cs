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
    public void The_computer_is_kept_awake_for_as_long_as_a_lab_job_holds_the_gate()
    {
        var guard = new PlanRunnerTestBase.CountingSleepGuard();
        var gate = new LabJobGate { SleepGuard = guard };
        LabJobLease job = gate.TryAcquire(ModelLabTrainingService.JobKind)!;

        Assert.Null(gate.TryAcquire(ModelLabComparisonService.JobKind));
        Assert.Equal((1, 0), (guard.Held, guard.Released));

        job.Dispose();
        job.Dispose();

        Assert.Equal((1, 1), (guard.Held, guard.Released));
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

    [Theory]
    [InlineData(ModelLabTrainingService.JobKind, "A model lab training job is running")]
    [InlineData(LabJobGate.Question, "A question to the lab's models is running")]
    [InlineData(ModelLabRuntimeUpdateService.JobKind, "A training environment update is running")]
    public void A_lab_job_that_needs_the_card_keeps_plans_from_starting_and_is_named(string kind, string reason)
    {
        var gate = new LabJobGate();
        using (gate.TryAcquire(kind))
        {
            Assert.StartsWith(reason, gate.PlanRefusal(), StringComparison.Ordinal);
        }

        Assert.Null(gate.PlanRefusal());
    }

    [Fact]
    public void A_comparison_gives_way_to_a_plan_so_it_refuses_none()
    {
        var gate = new LabJobGate();
        using LabJobLease? lease = gate.TryAcquire(ModelLabComparisonService.JobKind);

        Assert.Null(gate.PlanRefusal());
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
