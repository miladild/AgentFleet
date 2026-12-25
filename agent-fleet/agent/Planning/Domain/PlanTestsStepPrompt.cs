namespace AgentFleet;

/// <summary>The prompt text for tests-first plans and for the tests step itself, and the list of requirements a tests step must cover.</summary>
internal static class PlanTestsStepPrompt
{
    /// <summary>The rules the plan-writing model follows to split work into a tests step and an implementation step.</summary>
    internal const string PlanningRules = """


        Tests first overrides the instruction to write a piece of code and its test in the same step.
        For each piece of new behaviour, first create a skeleton if the code under test does not exist:
        an ordinary step with names, signatures and bodies that throw "not implemented", checked by a build or syntax check.
        Then use a step whose "kind" field is the string "tests" (an extra field on the step object, beside title and files), only test files, and a verify command that runs just those tests.
        Those tests must FAIL until the behaviour exists. Follow it with an ordinary implementation step whose verify
        command runs those tests. The last step still runs the whole project's checks and is never a tests step.
        Also pass the task's requirements to propose_plan as requirements: one per must or should clause, named edge case
        or example, each written so a test can check it. The tests steps cover them: each test name starts with the ids
        of the requirements it covers, and the last tests step must cover every requirement.
        """;

    /// <summary>The instructions added to a tests step's brief: write only tests, and expect them to fail until the behaviour exists.</summary>
    internal const string Addendum = """
        This is a tests step. These instructions override the ordinary requirement to make the check pass or stop when it passes.
        Write only tests. Do not create or change implementation files. The tests must fail now because the behaviour does not
        exist yet, and pass once it does. Each test checks one stated behaviour with a plain name. Cover the edge cases the task
        names. A test calls the code and checks what it does; it never searches the source text for words,
        and it does not take markup as proof that something happens. The tests are frozen after this step, so do not put off to
        later tests what this step asks for. Never write an assertion that cannot fail, such as `assert.ok(true)`.
        All tests together must be able to pass: the same input, default or field has one expected value in the whole file. Take it from the task's text;
        where the text leaves it open, choose once and keep to it. Before you finish, read your tests once more and compare the values they expect.
        Read the existing code that a test calls. Where that code fetches, awaits or sets a timer first, let the test wait for it before it looks at the result.
        Run just those tests with the approved check. A real failing test is the required
        outcome; a build error or an import error is not. In JavaScript and TypeScript, load a module that does not exist yet with `await import()` inside each test:
        a static import of it stops the whole file. If tests cannot import the code under test, say so with report_blocker.
        """;

    /// <summary>Adds the tests-step addendum, and the requirement list when there is one, after the brief.</summary>
    /// <param name="brief">The step brief the addendum follows, or null or empty when there is none.</param>
    /// <param name="requirements">The plan's requirements, each of which needs a test; null when the plan lists none.</param>
    internal static string Append(string? brief, IReadOnlyList<PlanRequirement>? requirements = null)
    {
        string addendum = requirements is { Count: > 0 } ? Addendum + "\n\n" + RequirementList(requirements) : Addendum;
        return string.IsNullOrEmpty(brief) ? addendum : brief + "\n\n" + addendum;
    }

    /// <summary>The requirement lines a tests step is told to cover, with the rule for naming each test after the ids it covers.</summary>
    /// <param name="requirements">The requirements to list.</param>
    internal static string RequirementList(IReadOnlyList<PlanRequirement> requirements) =>
        "The plan lists these requirements. Each one needs at least one test that covers it:\n" +
        string.Join("\n", requirements.Select(requirement => $"- {requirement.Id}: {requirement.Text}")) +
        "\nEach test name must start with the ids of the requirements it covers, for example test(\"R3 R4: rejects leading zeros\", ...), " +
        "or in C# a method named R3_R4_rejects_leading_zeros. A requirement that no test name starts with is not accepted.";
}
