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
}
