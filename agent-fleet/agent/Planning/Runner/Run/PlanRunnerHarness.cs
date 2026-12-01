namespace AgentFleet;

internal sealed partial class PlanRunner
{
    /// <summary>The run-log kind of the line that names the hardening options a run used.</summary>
    private const string HarnessOptionsKind = "harness-options";

    // Written once at the start of every run, so two runs can be compared knowing which parts were on.
    private void LogHarnessOptions(string planId)
    {
        _store.AddEvent(planId, null, null, HarnessOptionsKind, detail: _options.Harness.Describe());
        _hubMode.RunStarted(planId);
    }
}
