using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

// Pins what the check healer does today, called directly: a check that cannot finish or run is audited, the audit's
// proposal is applied when the guard accepts it, and otherwise the step parks or the round goes on.
public sealed class CheckHealerTests : PlanTestBase
{
    private const string BuildOnly = """{"scripts":{"dev":"tsx watch src/index.ts","build":"tsc"}}""";

    // The project folder the checks run in: a package.json whose scripts are the ones the proposals name.
    private string ProjectDirectory
    {
        get
        {
            string directory = Path.Combine(PlansDirectory, "project");
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "package.json"), BuildOnly);
            return directory;
        }
    }

    private PlanRecord PlanWith(string verify, string? healChecks = null, params PlanStepInput[] extra)
    {
        PlanStepInput[] steps = [new PlanStepInput("Run the project", "Make it work", [], verify, "standard"), .. extra];
        PlanRecord plan = Store.Create(new PlanDraft("Heal", "Make the project work", ProjectDirectory, ["a"], ["q?"], ["r"], null, null, steps));
        return healChecks is null ? plan : Store.Approve(plan.Id, healChecks: healChecks, autoRetries: 0)!;
    }

    private CheckHealer Healer(FakeStepAgent agent)
    {
        var core = new PlanRunnerCore(Store, new PlanTools(Store, TestDoubles.Valid, (command, _, _) => Task.FromResult(TestDoubles.Pass(command))),
            agent, NullLogger.Instance, new PlanRunnerOptions(), new PlanRunnerServices(), new PlanRunnerClock());
        return new CheckHealer(core, new StepParking(core, new PlanRunContexts(Store, null)));
    }

    private static CheckDefect NeverFinishes() => new(CheckDefectKind.NeverFinishes, "`npm run dev` starts a server and never exits.");

    private static CheckDefect TimedOut() => new(CheckDefectKind.TimedOut, "the check hit its time limit");

    private CheckHealer.HealRequest Request(PlanRecord plan, CheckDefect defect, string? workMachine = null) =>
        new(plan, plan.Steps[0], 1, plan.Steps[0].Tier, 1, 1, defect, "output", null, "windows", workMachine);

    [Fact]
    public async Task An_accepted_proposal_replaces_a_check_that_never_finishes_and_names_the_auditor()
    {
        PlanRecord plan = PlanWith("npm run dev");
        FakeStepAgent agent = new((_, _, _) => Task.FromResult("Did the work.")) { Auditor = _ => FakeStepAgent.Proposes("npm run build", "dev starts a server") };

        HealOutcome outcome = await Healer(agent).HealCheckAsync(Request(plan, NeverFinishes(), workMachine: "worker-a"), default);

        Assert.Equal(HealKind.Healed, outcome.Kind);
        PlanStep healed = Store.Get(plan.Id)!.Steps[0];
        Assert.Equal("npm run build", healed.Verify);
        Assert.Equal("npm run dev", healed.OriginalVerify);
        PlanRunEvent change = Assert.Single(Store.Get(plan.Id)!.Events!, e => e.Kind == RunEventKind.CheckHealed);
        Assert.Equal("npm run dev", change.CheckBefore);
        Assert.Equal("npm run build", change.CheckAfter);

        // The step's own tier audits, on the machine that did the work, in the check-audit role.
        FakeAuditCall audit = Assert.Single(agent.Audits);
        Assert.Equal(PlanRunnerToolPolicy.CheckAuditRole, audit.Role);
        Assert.Equal("standard", audit.Tier);
        Assert.Equal("worker-a", audit.Machine);
        Assert.Empty(agent.Calls);
    }

    [Fact]
    public async Task A_proposal_the_guard_refuses_is_asked_for_once_more_and_when_that_is_refused_too_the_step_parks()
    {
        PlanRecord plan = PlanWith("npm run dev");
        FakeStepAgent agent = new((_, _, _) => Task.FromResult("Did the work.")) { Auditor = _ => FakeStepAgent.Proposes("echo ok") };

        HealOutcome outcome = await Healer(agent).HealCheckAsync(Request(plan, NeverFinishes()), default);

        Assert.Equal(HealKind.Park, outcome.Kind);
        Assert.Contains("The proposal `echo ok` was refused", outcome.Reason);
        Assert.Equal(2, agent.Audits.Count);
        Assert.Equal(2, Store.Get(plan.Id)!.Events!.Count(e => e.Kind == RunEventKind.CheckAudit && e.FailureClass == "Refused"));
        Assert.Equal("npm run dev", Store.Get(plan.Id)!.Steps[0].Verify);
    }

    [Fact]
    public async Task A_check_that_only_timed_out_with_no_usable_proposal_goes_on_without_parking()
    {
        PlanRecord plan = PlanWith("npm run dev");
        FakeStepAgent agent = new((_, _, _) => Task.FromResult("Did the work."));

        HealOutcome outcome = await Healer(agent).HealCheckAsync(Request(plan, TimedOut()), default);

        Assert.Equal(HealKind.Continue, outcome.Kind);
        Assert.Null(outcome.Reason);
        Assert.Equal("npm run dev", Store.Get(plan.Id)!.Steps[0].Verify);
        Assert.Contains(Store.Get(plan.Id)!.Events!, e => e.Kind == RunEventKind.CheckAudit && e.FailureClass == "NoDefect");
    }

    [Fact]
    public async Task A_check_that_never_finishes_with_no_usable_proposal_parks_the_step_with_the_reason()
    {
        PlanRecord plan = PlanWith("npm run dev");
        FakeStepAgent agent = new((_, _, _) => Task.FromResult("Did the work."));

        HealOutcome outcome = await Healer(agent).HealCheckAsync(Request(plan, NeverFinishes()), default);

        Assert.Equal(HealKind.Park, outcome.Kind);
        Assert.Contains("could not change it by itself", outcome.Reason);
        Assert.Contains("The audit proposed no replacement.", outcome.Reason);
        Assert.Equal("npm run dev", Store.Get(plan.Id)!.Steps[0].Verify);
        Assert.DoesNotContain(Store.Get(plan.Id)!.Events!, e => e.Kind == RunEventKind.CheckHealed);
    }

    [Fact]
    public async Task A_plan_set_to_ask_first_leaves_the_check_alone_and_records_the_proposal_for_the_user()
    {
        PlanRecord plan = PlanWith("npm run dev", healChecks: PlanHealChecks.Ask);
        FakeStepAgent agent = new((_, _, _) => Task.FromResult("Did the work."))
        {
            Auditor = _ => FakeStepAgent.Proposes("npm run build", "dev starts a server")
        };

        HealOutcome outcome = await Healer(agent).HealCheckAsync(Request(plan, NeverFinishes()), default);

        Assert.Equal(HealKind.Park, outcome.Kind);
        Assert.Contains("This plan is set to ask first", outcome.Reason);
        Assert.Contains("`npm run build`", outcome.Reason);
        Assert.Contains("Approve the plan again", outcome.Reason);
        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal("npm run dev", after.Steps[0].Verify);
        Assert.Null(after.Steps[0].OriginalVerify);
        Assert.Single(after.Events!, e => e.Kind == RunEventKind.CheckAudit && e.FailureClass == "Asked");
        Assert.DoesNotContain(after.Events!, e => e.Kind == RunEventKind.CheckHealed);
    }

    [Fact]
    public async Task An_auditor_that_cannot_answer_parks_a_check_that_never_finishes_with_the_error_in_the_reason()
    {
        PlanRecord plan = PlanWith("npm run dev");
        FakeStepAgent agent = new((_, _, _) => Task.FromResult("Did the work.")) { Auditor = _ => throw new InvalidOperationException("tool host offline") };

        HealOutcome outcome = await Healer(agent).HealCheckAsync(Request(plan, NeverFinishes()), default);

        Assert.Equal(HealKind.Park, outcome.Kind);
        Assert.Contains("The audit of the check could not run: tool host offline", outcome.Reason);
        Assert.Single(Store.Get(plan.Id)!.Events!, e => e.Kind == RunEventKind.CheckAudit && e.FailureClass == "Unavailable");
    }

    [Fact]
    public async Task A_check_already_changed_twice_is_not_audited_again_and_a_timed_out_one_just_goes_on()
    {
        PlanRecord plan = PlanWith("npm run dev");
        Store.AddEvent(plan.Id, RunEvents.ForStep(1, 1, "standard", RunEventKind.CheckHealed, "first change"));
        Store.AddEvent(plan.Id, RunEvents.ForStep(1, 2, "standard", RunEventKind.CheckHealed, "second change"));
        FakeStepAgent agent = new((_, _, _) => Task.FromResult("Did the work."));
        CheckHealer healer = Healer(agent);

        HealOutcome parked = await healer.HealCheckAsync(Request(plan, NeverFinishes()), default);
        Assert.Equal(HealKind.Park, parked.Kind);
        Assert.Contains("was already changed 2 times", parked.Reason);

        HealOutcome carriedOn = await healer.HealCheckAsync(Request(plan, TimedOut()), default);
        Assert.Equal(HealKind.Continue, carriedOn.Kind);
        Assert.Empty(agent.Audits);
    }

    [Fact]
    public async Task A_check_that_timed_out_stops_being_audited_after_two_idle_audits_but_one_that_never_finishes_is_still_audited()
    {
        PlanRecord plan = PlanWith("npm run dev");
        Store.AddEvent(plan.Id, RunEvents.ForStep(1, 1, "standard", RunEventKind.CheckAudit, "first") with { FailureClass = "Started" });
        Store.AddEvent(plan.Id, RunEvents.ForStep(1, 2, "standard", RunEventKind.CheckAudit, "second") with { FailureClass = "Started" });
        FakeStepAgent agent = new((_, _, _) => Task.FromResult("Did the work."));
        CheckHealer healer = Healer(agent);

        HealOutcome ignored = await healer.HealCheckAsync(Request(plan, TimedOut()), default);
        Assert.Equal(HealKind.Continue, ignored.Kind);
        Assert.Empty(agent.Audits);

        HealOutcome audited = await healer.HealCheckAsync(Request(plan, NeverFinishes()), default);
        Assert.Equal(HealKind.Park, audited.Kind);
        Assert.Single(agent.Audits);
    }

    [Fact]
    public async Task Before_a_step_starts_a_check_that_never_finishes_is_healed_and_the_steps_that_are_not_pending_are_left_alone()
    {
        PlanRecord plan = PlanWith("npm run dev", null,
            new PlanStepInput("Already finished", "Done earlier", [], "npm run dev", "standard"));
        plan = Store.Update(plan.Id, current => current.WithStep(2, step => step with { Status = StepStatus.Done }))!;
        FakeStepAgent agent = new((_, _, _) => Task.FromResult("Did the work."))
        {
            Auditor = _ => FakeStepAgent.Proposes("npm run build", "dev starts a server")
        };

        await Healer(agent).PreflightChecksAsync(plan.Id, [1, 2], default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal("npm run build", after.Steps[0].Verify);
        Assert.Equal("npm run dev", after.Steps[0].OriginalVerify);
        Assert.Equal(StepStatus.Pending, after.Steps[0].Status);
        Assert.NotEqual(PlanStatus.Blocked, after.Status);
        Assert.Equal("npm run dev", after.Steps[1].Verify);
        Assert.Single(agent.Audits);
    }

    [Fact]
    public async Task Before_a_step_starts_a_check_that_never_finishes_with_no_replacement_parks_the_step_with_the_reason()
    {
        PlanRecord plan = PlanWith("npm run dev");
        FakeStepAgent agent = new((_, _, _) => Task.FromResult("Did the work."));

        await Healer(agent).PreflightChecksAsync(plan.Id, [1], default);

        // The healer parks the step only; the plan's own status is set by the runner, not here.
        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Running, after.Status);
        Assert.Equal(StepStatus.Parked, after.Steps[0].Status);
        Assert.Equal("npm run dev", after.Steps[0].Verify);
        Assert.Contains("could not change it by itself", after.Steps[0].Note);
    }
}
