namespace AgentFleet;

/// <summary>
/// What the runner asks a second model when the fixed tests of an earlier step stay red: is a test wrong, or the code? The model that
/// writes the code cannot change a fixed test, so a wrong one costs every round of its step. The answer has the form of StepReview.
/// </summary>
internal static class FixedTestsReview
{
    // The end of the check's output holds the failures and their messages.
    private const int MostCharactersOfOutput = 5_000;

    /// <summary>The prompt that shows the fixed tests, the code as it is and the failing check, and asks which of them is wrong.</summary>
    public static string BuildPrompt(PlanRecord plan, PlanStep step, ReviewMaterial material, string checkOutput)
    {
        string output = checkOutput.Trim();
        string end = output.Length <= MostCharactersOfOutput ? output : output[^MostCharactersOfOutput..];
        return StepReview.BuildPrompt(plan, step, material,
            "An earlier step wrote its tests and they are fixed. A different model writes the code, and the same tests keep failing.",
            $"The approved check, which failed: `{step.Verify}`\n```\n{end}\n```", Instructions);
    }

    /// <summary>What the reviewer is asked once more when its answer cannot be used.</summary>
    public const string AskForTheList =
        "That answer cannot be used. Do not read files or write commands. Answer again with one line for every failing test, each starting with MISSING when the test is wrong " +
        "or with OK when the code is wrong, as described, and then the line RESULT: PASS or RESULT: FAIL.";

    /// <summary>What the tests' writer is told when its fixed tests are opened again.</summary>
    public static string ReopenedMessage(string findings) =>
        "Your tests were accepted and fixed, but the next step could not pass them. A second model read them against the code and found that these are wrong:\n" +
        findings.Trim() + "\n" +
        "Correct only what is wrong in the test file and keep every other test as it is. Do not remove a test or make it check less. The code of the next step was taken away again, " +
        "so the tests must fail now because the feature is missing.";

    /// <summary>What the step's own model is told when the second model finds the fixed tests right.</summary>
    public static string TestsAreRightNote(string answer) =>
        "A second model read the fixed tests against your code. It says that the tests are right, and what the code still has to do:\n" + RunText.Cut(answer.Trim(), 2_500);

    private const string Instructions = """
        For every test that the check reports as failing, find out who is wrong: the test or the code. The code is often just not finished, and that is no fault of the test.
        Follow the test line by line: what it prepares, what it calls, what the code then does, and what the test looks at and when. Read the files that the test loads with read_file when they are not shown.
        Write one line for every failing test, in one of these forms:
        OK | the test's name | the test is right: what the code still has to do, with the file and the function
        MISSING | the test's name: what is wrong in the test, in one sentence | the line of the test, copied exactly, and why no correct program can pass it
        A test is wrong only in these cases:
        - it demands another value than the step's text, or than another fixed test demands for the same input;
        - it demands a value that a correct program does not give for this input (work it out);
        - it looks at the result before the code can have it: the code fetches, awaits or sets a timer first, and the test does not wait for that;
        - its own preparation is broken: it calls or replaces something in a way that cannot work whatever the code does.
        It is not wrong because it is strict, because it asks for a name or a file that you would have chosen differently, or because the code of now does not do it yet. When you are not sure, the test is right: write OK.
        End with one line: RESULT: PASS when no line starts with MISSING, or RESULT: FAIL.
        """;
}
