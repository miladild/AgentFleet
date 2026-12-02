namespace AgentFleet.Tests;

// A step's starting state is kept beside the plan, so a restart or a re-approval does not take a new one. A "restart" here is a
// second runner over the same store: the first run is cut by cancelling its token from inside the model call, the way a clean
// shutdown cuts it, and the step stays running with its starting state on disk.
public sealed partial class PlanRunnerTests
{
    private const string BaselineTakenEvent = "step-baseline-taken";
    private const string BaselineRetakenEvent = "step-baseline-retaken";
    private const string BaselineUnsavedEvent = "step-baseline-unsaved";
    private const string UnlistedFilesEvent = "unlisted-files";

    private static string FingerprintForTest(PlanStep step) => StepBaselines.FingerprintOf(step);

    private string BaselineFolder(string planId, int stepId) => Path.Combine(PlansDirectory, "step-baselines", planId, stepId.ToString());

    private PlanRunner GitRunner(IStepAgent agent, Func<string, string>? verify = null) =>
        new PlanRunnerBuilder(Store)
            .WithTools(new PlanTools(Store, Valid, (command, directory, cancellationToken) => command.StartsWith("git ", StringComparison.Ordinal)
                ? FailFirstTests.RunShell(command, directory, cancellationToken)
                : Task.FromResult((verify ?? Pass)(command))))
            .WithAgent(agent)
            .WithTransientDelay(_ => TimeSpan.Zero)
            .WithDelayAsync((_, _) => Task.CompletedTask)
            .Build();

    // An approved plan whose project folder is the given one.
    private PlanRecord ApprovedInProject(string project, params PlanStepInput[] steps)
    {
        PlanRecord plan = Store.Update(NewPlan(steps).Id, current => current with { WorkingDirectory = project })!;
        return Store.Approve(plan.Id, autoRetries: 0)!;
    }

    private static IReadOnlyList<PlanRunEvent> EventsOf(FleetPlanStore store, string planId, string kind) =>
        (store.Get(planId)?.Events ?? []).Where(runEvent => runEvent.Kind == kind).ToArray();

    // A step that writes helper.js in its first round and changes src/limit.cs in every round, so its work is visible to the checks.
    // The checks fail until the test sets passing; the step then parks (autoRetries is 0).
    private static FakeStepAgent HelperWriter(string project)
    {
        int calls = 0;
        return new FakeStepAgent((_, _, _) =>
        {
            calls++;
            if (calls == 1)
            {
                File.WriteAllText(Path.Combine(project, "helper.js"), "helper\n");
            }

            File.WriteAllText(Path.Combine(project, "src", "limit.cs"), $"code {calls}\n");
            return Task.FromResult("Changed the limit.");
        });
    }

    // The user's own notes file must never appear as the step's unlisted files or in its done note.
    private void AssertUserNotesNotCharged(string planId)
    {
        Assert.All(DetailsOf(Store, planId, UnlistedFilesEvent), detail => Assert.DoesNotContain("notes.md", detail, StringComparison.Ordinal));
        Assert.All(DetailsOf(Store, planId, RunEventKind.StepDone), detail => Assert.DoesNotContain("notes.md", detail, StringComparison.Ordinal));
    }

    private static string[] DetailsOf(FleetPlanStore store, string planId, string kind) =>
        EventsOf(store, planId, kind).Select(runEvent => runEvent.Detail).ToArray();

    // The step is retried after the user's changes: the test's checks pass from now on.
    private async Task RetryAfterParkAsync(PlanRunner runner, PlanRecord plan)
    {
        Store.RetryStep(plan.Id, 1);
        if (Store.Get(plan.Id)!.Status == PlanStatus.Blocked)
        {
            Store.Approve(plan.Id, autoRetries: 0);
        }

        await runner.RunPlanAsync(plan.Id, default);
    }
}
