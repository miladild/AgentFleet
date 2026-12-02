using static AgentFleet.Tests.TestDoubles;

namespace AgentFleet.Tests;

public sealed partial class PlanContextTests : ContextTestBase
{
    [Fact]
    public async Task A_step_that_passes_its_check_but_never_created_its_file_is_not_done_and_is_retried()
    {
        PlanRecord plan = Approved(Plans, Step("Write the tests", "a.txt"));
        int calls = 0;
        var agent = new FakeStepAgent((prompt, _, _) =>
        {
            // The first two attempts claim success without creating anything (a check like `node --test` passes with no tests).
            if (++calls == 3)
            {
                File.WriteAllText(File1, "finally written");
            }

            return Task.FromResult("Done, all good.");
        });

        await Runner(agent).RunPlanAsync(plan.Id, default);

        PlanRecord after = Plans.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal(3, agent.Calls.Count);
        Assert.Contains("do not exist: a.txt", agent.Calls[1].Prompt);
    }

    [Fact]
    public async Task A_step_that_never_creates_its_file_blocks_the_plan_and_says_which_file()
    {
        PlanRecord plan = Approved(Plans, Step("Write the tests", "a.txt"));

        await Runner(new FakeStepAgent((_, _, _) => Task.FromResult("Done."))).RunPlanAsync(plan.Id, default);

        PlanRecord after = Plans.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.Contains("a.txt", Store.EventsOfKinds(after.ContextId!, [FleetContextEventKind.Verification], 10).Last().Payload.GetProperty("output").GetString());
    }

    [Fact]
    public async Task A_check_that_never_finishes_and_cannot_be_healed_blocks_the_plan_before_any_attempt_and_says_why()
    {
        File.WriteAllText(Path.Combine(_project, "package.json"), """{ "scripts": { "dev": "tsx watch src/index.ts" } }""");
        PlanRecord plan = Plans.Approve(Plans.Create(new PlanDraft("Run it", "Run the project", _project, [], [], [], null, null,
            [new PlanStepInput("Start the development server", "npm run dev", ["src/index.ts"], "npm run dev", "standard")])).Id, autoRetries: 0)!;
        var agent = new FakeStepAgent((_, _, _) => Task.FromResult("Started."));

        await Runner(agent).RunPlanAsync(plan.Id, default);

        PlanRecord after = Plans.Get(plan.Id)!;
        Assert.Empty(agent.Calls);
        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.Equal(0, after.Steps[0].Attempts);
        PlanRunEvent blocked = Assert.Single(after.Events!, e => e.Kind == RunEventKind.PlanBlocked);
        Assert.Contains("does not exit on its own", blocked.Detail);
        Assert.Contains("skip the step", blocked.Detail);
        Assert.Contains("proposed no replacement", blocked.Detail);
    }

    [Fact]
    public async Task A_file_that_already_existed_is_not_required_to_be_created_so_a_removal_step_can_pass()
    {
        File.WriteAllText(File1, "old");
        PlanRecord plan = Approved(Plans, Step("Remove the old file", "a.txt"));

        await Runner(new FakeStepAgent((_, _, _) =>
        {
            File.Delete(File1);
            return Task.FromResult("Removed.");
        })).RunPlanAsync(plan.Id, default);

        Assert.Equal(PlanStatus.Done, Plans.Get(plan.Id)!.Status);
    }

    [Fact]
    public async Task A_blocked_plan_leaves_the_error_and_a_checkpoint_in_the_record()
    {
        PlanRecord plan = Approved(Plans, Step("Never passes", "a.txt"));
        var tools = new PlanTools(Plans, Valid, (_, _, _) => Task.FromResult("Exit code: 1\n--- stdout ---\nboom"), Journal);
        var runner = RecordingRunner(new FakeStepAgent((_, _, _) => Task.FromResult("ok")), tools);

        await runner.RunPlanAsync(plan.Id, default);

        string contextId = Plans.Get(plan.Id)!.ContextId!;
        Assert.Equal(PlanStatus.Blocked, Plans.Get(plan.Id)!.Status);
        Assert.Contains(Store.EventsOfKinds(contextId, [FleetContextEventKind.Error], 10), e => ContextText.String(e.Payload, "message")!.Contains("did not pass"));
        // Every round's check is in the record: the worker's three rounds, then the fresh conversation's three.
        Assert.Equal(2 * RepairLadder.DefaultRoundsPerRung, Store.EventsOfKinds(contextId, [FleetContextEventKind.Verification], 10).Count);
        Assert.Equal("plan-blocked", Store.LatestCheckpoint(contextId)!.Kind);
    }
}
