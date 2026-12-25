namespace AgentFleet;

/// <summary>
/// What the runner asks a model that did not write a step's new tests, before the tests are fixed. Their check only shows that they fail
/// while the feature is missing. Tests that contradict each other fail too, and then no code can ever pass them: once one test wanted
/// "USD" and another "$" for the same default, and the next step worked on it in vain. The answer has the form of StepReview.
/// </summary>
internal static class TestsReview
{
    /// <summary>The prompt that asks the reviewer to compare the assertions with each other and with the step's text.</summary>
    public static string BuildPrompt(PlanRecord plan, PlanStep step, ReviewMaterial material) => StepReview.BuildPrompt(plan, step, material,
        "A different model wrote these tests.", check: null, Instructions);

    /// <summary>What the reviewer is asked once when its answer has no verdict, or says FAIL and does not say what is wrong.</summary>
    public const string AskForTheList =
        "That answer cannot be used: it does not name a problem. Do not read files or write commands. Answer again with part 2 only: one line for every problem, " +
        "each starting with MISSING as described, or the one line that starts with OK, and then the line RESULT: PASS or RESULT: FAIL.";

    /// <summary>What goes back to the tests' model when the reviewer answered FAIL.</summary>
    public static string RejectionMessage(string findings) =>
        "Not accepted: a reviewer who did not write these tests compared them with each other and with the step's text, and found problems in them.\n" +
        findings.Trim() + "\n" +
        "Decide from the step's text which value is right, and correct the test that is wrong. The tests must still fail while the feature is missing. " +
        "Where the reviewer is mistaken, leave the test as it is and say why in one sentence.";

    private const string Instructions = """
        The files above are tests that were just written for a feature that does not exist yet, so it is right that they fail now. After your review they are fixed for good: other models then write the feature until every test passes, and nobody may correct a test. A wrong test makes the whole job impossible. Find the assertions that no correct program can satisfy together, and those that say something else than the step's text.
        Work in two parts.
        Part 1: go through every assertion in every test, the ones in loops too. For each one write a line:
        EXPECTS | the function or element and the exact input or state | the exact value that is demanded | the name of the test
        Follow a value that comes from a variable or from a default back to where it is set, and write what it really is.
        Part 2: compare the lines of part 1 with each other and with the step's text. Look at each of these, and write a line for every problem:
        MISSING | what is wrong, in one sentence | the two assertions, or the assertion and the sentence of the text, copied exactly
        - two lines demand different values for the same thing: the same field of the same result, the same default, the same input;
        - a line contradicts what its own input says, or the way the other lines treat such an input;
        - a value that the step's text names differently, or that a correct program would not give for this input (work it out);
        - a test that reads the text of a source file instead of running it (a stylesheet or a settings file cannot be run, so reading its values is right), or that would pass without the feature;
        - a test that prepares an input and never gives it to the code, so that its name promises more than it checks;
        - a test that looks at a result too early: where the code it loads fetches, awaits or sets timers first, the test has to wait for that. Read the existing file that the test loads (read_file) and follow what happens between the call and the assertion.
        - a test that makes up data which existing code of the project sends or saves (the reply of a route, a record, a file): find the code that makes that data (search_files, read_file) and compare the field names and the kinds of the values. A name that the real code does not use is a problem, because the feature then works in the test only.
        A test may load a new file that the step's text does not name: that is no problem.
        Do not report style, naming, or a test that you would only have written in another way. When you are not sure that a correct program must fail, leave it out. Decide first, and write the line only for what is wrong.
        When there is no problem, write one line: OK | the tests agree with each other and with the step's text | the number of assertions you compared.
        End with one line: RESULT: PASS when no line starts with MISSING, or RESULT: FAIL.
        """;
}
