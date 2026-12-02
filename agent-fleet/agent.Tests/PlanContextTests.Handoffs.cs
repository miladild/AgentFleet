using Microsoft.Extensions.Logging.Abstractions;
using static AgentFleet.Tests.TestDoubles;

namespace AgentFleet.Tests;

public sealed partial class PlanContextTests : ContextTestBase
{
    [Fact]
    public async Task Step_two_receives_what_step_one_decided_handed_over_and_produced()
    {
        PlanRecord plan = Approved(Plans, Step("Write the limiter", "a.txt"), Step("Write the tests", "b.txt"));
        string? injectedForStepTwo = null;
        var agent = new FakeStepAgent((prompt, _, _) =>
        {
            if (prompt.Contains("(1 of 2)"))
            {
                File.WriteAllText(File1, "class Limiter {}");
                Journal.RecordDecision("Use a token bucket, refilled once a second", "simplest correct option");
            }
            else
            {
                injectedForStepTwo = Journal.BuildInjection("worker1");
                File.WriteAllText(Path.Combine(_project, "b.txt"), "tests");
            }

            return Task.FromResult("Done.\n\n_— via worker1_");
        });

        await Runner(agent).RunPlanAsync(plan.Id, default);

        Assert.Equal(PlanStatus.Done, Plans.Get(plan.Id)!.Status);
        Assert.NotNull(injectedForStepTwo);
        Assert.Contains("token bucket", injectedForStepTwo);
        Assert.Contains("Handoff from step 1 on worker1", injectedForStepTwo);
        Assert.Contains("Do step 2, Write the tests", injectedForStepTwo);
        Assert.Contains(File1, injectedForStepTwo, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("unchanged", injectedForStepTwo);
        Assert.Contains("requests are keyed by address", injectedForStepTwo);

        string contextId = Plans.Get(plan.Id)!.ContextId!;
        Assert.True(FleetRequestContext.IsValidContextId(contextId));
        Assert.Equal(2, Store.ListHandoffs(contextId, 10).Count);
        Assert.Equal(2, Store.EventsOfKinds(contextId, [FleetContextEventKind.Verification], 10).Count);
        Assert.Equal(2, Store.ListArtifacts(contextId).Count);
        Assert.All(Store.ListTasks(contextId).Where(t => t.Kind == "step"), t => Assert.Equal(StepStatus.Done, t.Status));
        Assert.Equal(PlanStatus.Done, Store.ListTasks(contextId).Single(t => t.Kind == "plan").Status);
        Assert.NotNull(Store.LatestCheckpoint(contextId));
    }

    [Fact]
    public void A_recovered_check_failure_and_runtime_error_are_in_the_next_agents_handoff()
    {
        PlanRecord plan = Approved(Plans, Step("Fix the check", "a.txt"), Step("Continue the work", "b.txt"));
        var recorder = new PlanContextRecorder(Store, Plans, NullLogger.Instance);
        string contextId = recorder.ResolveContext(plan)!;
        recorder.RunStarted(contextId, plan, continuing: false);
        PlanStep first = plan.Steps[0];
        string taskId = FleetPlanContext.StepTaskId(plan.Id, first.Id);

        using (Scope(contextId, taskId))
        {
            Journal.RecordError("worker1", "tool", "run_command returned exit code 1");
        }

        recorder.CheckResult(contextId, plan, first, new CheckAttempt(Attempt: 1, Passed: false, Output: "expected output was missing", Node: "worker1"));
        long passed = recorder.CheckResult(contextId, plan, first, new CheckAttempt(Attempt: 2, Passed: true, Output: "all good", Node: "hub"))!.Value;
        recorder.StepDone(contextId, plan, first, new StepDoneEvidence(passed, "hub"));

        string nextTask = FleetPlanContext.StepTaskId(plan.Id, plan.Steps[1].Id);
        using (Scope(contextId, nextTask))
        {
            string? injected = Journal.BuildInjection("worker2");
            Assert.Contains("run_command returned exit code 1", injected);
            Assert.Contains("FAILED check - expected output was missing", injected);
            Assert.Contains("check` passed", injected);
        }

        HandoffEnvelope handoff = Store.ListHandoffs(contextId, 10).Single().Envelope;
        Assert.Contains(Store.EventsOfKinds(contextId, [FleetContextEventKind.Error], 10).Single().Id, handoff.SourceEventIds);
        Assert.Contains(Store.EventsOfKinds(contextId, [FleetContextEventKind.Verification], 10).Single(e => ContextText.Bool(e.Payload, "passed") == false).Id, handoff.SourceEventIds);
    }

    [Fact]
    public async Task A_file_changed_outside_the_plan_between_steps_is_flagged_to_the_next_agent_and_noted()
    {
        PlanRecord plan = Approved(Plans, Step("Create a", "a.txt"), Step("Unrelated work", "b.txt"), Step("Use a", "c.txt"));
        string? injectedForStepThree = null;
        var agent = new FakeStepAgent((prompt, _, _) =>
        {
            if (prompt.Contains("(1 of 3)"))
            {
                File.WriteAllText(File1, "original");
            }
            else if (prompt.Contains("(2 of 3)"))
            {
                File.WriteAllText(File1, "edited behind the record's back");
                File.WriteAllText(Path.Combine(_project, "b.txt"), "step two's own file");
            }
            else
            {
                injectedForStepThree = Journal.BuildInjection("hub");
                File.WriteAllText(Path.Combine(_project, "c.txt"), "step three's own file");
            }

            return Task.FromResult("ok");
        });

        await Runner(agent).RunPlanAsync(plan.Id, default);

        Assert.Contains("CHANGED since it was recorded", injectedForStepThree);
        string contextId = Plans.Get(plan.Id)!.ContextId!;
        FleetContextEvent note = Assert.Single(Store.EventsOfKinds(contextId, [FleetContextEventKind.ArtifactDiverged], 10), e => ContextText.Bool(e.Payload, "exists") == true);
        Assert.NotEqual(ContextText.String(note.Payload, "recordedSha256"), ContextText.String(note.Payload, "currentSha256"));
    }

    [Fact]
    public async Task A_file_that_vanishes_between_steps_is_reported_missing()
    {
        PlanRecord plan = Approved(Plans, Step("Create a", "a.txt"), Step("Remove a", "b.txt"), Step("Use a", "c.txt"));
        string? injectedForStepThree = null;
        var agent = new FakeStepAgent((prompt, _, _) =>
        {
            if (prompt.Contains("(1 of 3)"))
            {
                File.WriteAllText(File1, "original");
            }
            else if (prompt.Contains("(2 of 3)"))
            {
                File.Delete(File1);
                File.WriteAllText(Path.Combine(_project, "b.txt"), "step two's own file");
            }
            else
            {
                injectedForStepThree = Journal.BuildInjection("hub");
                File.WriteAllText(Path.Combine(_project, "c.txt"), "step three's own file");
            }

            return Task.FromResult("ok");
        });

        await Runner(agent).RunPlanAsync(plan.Id, default);

        Assert.Contains("MISSING now", injectedForStepThree);
        Assert.Contains(Store.VerifyArtifacts(Plans.Get(plan.Id)!.ContextId!), v => !v.Exists);
    }

    [Fact]
    public async Task Every_model_call_of_a_step_is_recorded_under_that_steps_task()
    {
        PlanRecord plan = Approved(Plans, Step("Only step", "a.txt"));
        var agent = new FakeStepAgent((_, _, _) =>
        {
            Journal.RecordRoute("worker1", "standard", "Off", "plan step");
            Journal.RecordToolExecution("c1", "write_file", "{\"path\":\"a.txt\"}", "written", false);
            return Task.FromResult("ok");
        });

        await Runner(agent).RunPlanAsync(plan.Id, default);

        string contextId = Plans.Get(plan.Id)!.ContextId!;
        string stepTask = FleetPlanContext.StepTaskId(plan.Id, 1);
        Assert.Contains(Store.AllEvents(contextId), e => e.Kind == FleetContextEventKind.Route && e.TaskId == stepTask);
        Assert.Contains(Store.AllEvents(contextId), e => e.Kind == FleetContextEventKind.ToolCall && e.TaskId == stepTask);
    }
}
