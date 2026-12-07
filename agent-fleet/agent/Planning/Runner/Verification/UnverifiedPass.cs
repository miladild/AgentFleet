namespace AgentFleet;

/// <summary>
/// Whether a passing check proves that the step's work is done: the reasons a passing check does not show it, and
/// the messages that say so.
/// </summary>
internal sealed class UnverifiedPass
{
    /// <summary>
    /// The reason code for a passing check when no round edited anything, although the step names files to change.
    /// </summary>
    internal const string NoChange = "no-change";

    /// <summary>The reason code for a passing check when the step names test files and none of them changed.</summary>
    internal const string NoTest = "no-test";

    /// <summary>The reason code for a passing check that ran no test.</summary>
    internal const string NoTestsRan = "no-tests-ran";

    private readonly FleetPlanStore _store;

    /// <summary>Takes the store that holds the plan's run events.</summary>
    public UnverifiedPass(FleetPlanStore store)
    {
        _store = store;
    }

    /// <summary>
    /// Why a passing check does not show that the step's work is done, or null when it does. First: the step names files to
    /// change and no round of it (this one or an earlier one, also before a retry) changed any, so the check passes on the
    /// project as it was. Then: the step names test files and none of them changed in any round, so the check can only be
    /// running the tests as they were, which say nothing about the new work. The last step of a longer plan is left out: it
    /// is the whole-project check, and its files are only the ones it may touch to fix what that check finds.
    /// </summary>
    public string? Reason(StepAttemptSite site, IReadOnlyList<string> changedFiles, bool isFinalValidation, string? checkOutput)
    {
        PlanRecord plan = site.Plan;
        PlanStep step = site.Step;
        ModelAttemptResult model = site.Model;
        // A check that ran no test says nothing about the work, whatever the step names (see CheckVacuity).
        if (CheckVacuity.NoTestsRan(checkOutput))
        {
            return NoTestsRan;
        }

        if (step.Files.Count == 0 || (isFinalValidation && plan.Steps.Count > 1))
        {
            return null;
        }

        IReadOnlyList<string> meaningful = StepFileRules.MeaningfulFiles(plan, step, changedFiles);
        PlanRunEvent[] earlier = [.. (_store.Get(plan.Id)?.Events ?? []).Where(runEvent => runEvent.StepId == step.Id && runEvent.Kind == RunEventKind.RoundClassified)];
        if (!EditHappened(plan, step, model, meaningful, earlier))
        {
            return NoChange;
        }

        // The test files the step names must change too, where git can say what changed.
        if (model.WorkBefore is not null && step.Files.Any(TestPaths.IsTestPath) && !NamedTestChanged(plan, step, meaningful, earlier))
        {
            return NoTest;
        }

        return null;
    }

    // An edit tool call counts as a change even where git saw none (the same content written again is rare, and a
    // project that git cannot read has no other sign); where git cannot tell, a model that ran tools may have edited
    // through a shell command, so only a round with no tool call at all is held to account. Rounds before this one (and
    // before a retry) may have made the changes that this round's check now passes on.
    private static bool EditHappened(PlanRecord plan, PlanStep step, ModelAttemptResult model, IReadOnlyList<string> meaningful, PlanRunEvent[] earlier)
    {
        bool edited = model.EditToolCalled || (model.WorkBefore is not null && meaningful.Count > 0) ||
                      earlier.Any(runEvent => runEvent.EditToolCalled == true ||
                          (runEvent.ChangedFiles is { } files ? StepFileRules.MeaningfulFiles(plan, step, files).Count > 0 : (runEvent.FilesChanged ?? 0) > 0));
        return edited || (model.WorkBefore is null && model.ToolCalls > 0);
    }

    private static bool NamedTestChanged(PlanRecord plan, PlanStep step, IReadOnlyList<string> meaningful, PlanRunEvent[] earlier) =>
        meaningful.Concat(earlier.SelectMany(runEvent => runEvent.ChangedFiles ?? []))
            .Any(file => TestPaths.IsTestPath(file) && StepFileRules.StepNames(plan, step, file));

    /// <summary>The message that refuses a passing check for the given reason, saying what the step must do instead.</summary>
    public static string Message(PlanStep step, string reason) => reason == NoTestsRan
        ? "Not accepted: the check passed, but it ran no test. The test runner counted only a file as a test, which happens when the test file does not " +
          "register any test with it: a script that prints its results does not fail when a result is wrong. Write the tests as test('name', () => { ... }) " +
          "(or it(...)) from the test runner the project uses, each asserting with its assert module, in the test file the step names, and make the whole check pass. " +
          "Write or change test files with the file tools (write_file / edit_file), not through shell commands or here-strings."
        : reason == NoTest
            ? $"Not accepted: this step names test files ({string.Join(", ", step.Files.Where(TestPaths.IsTestPath).Take(6))}), but none of them was changed. " +
          "Its check passes on the tests as they were, so it cannot show that the new work behaves as the step asks. " +
          "Add or extend a test in one of those files that fails without your change and passes with it, and make the whole check pass."
        : $"Not accepted: this step names files to change ({string.Join(", ", step.Files.Take(6))}), but nothing was changed in them or anywhere else, " +
          "and its check already passes on the project as it was, so the check cannot show that the work is done. " +
          "Do the work the step describes. Where the step names a test file, add or extend a test there that fails without your change and passes with it.";
}
