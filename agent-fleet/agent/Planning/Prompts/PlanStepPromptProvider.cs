using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace AgentFleet;

/// <summary>
/// The base of the providers that add text to a step's first prompt. Each one renders its text from the prompt data stored for the
/// step, and places it at its own offset in the prompt; the stored data is cleared once a provider that consumes it has run.
/// </summary>
internal abstract class PlanStepPromptProvider(bool consumesContext = false) : MessageAIContextProvider
{
    /// <summary>The session state key under which the step's prompt data is stored until the first model call.</summary>
    internal const string StateKey = "fleet:initial-step-prompt";

    /// <summary>
    /// Said to a model carrying out a step, in the first prompt, every repair message and the nudge. Measured on a 9B worker
    /// that was shown its failing tests: half of its turns wrote an analysis ("let me recount... wait...") until the 4096-token
    /// limit and called no tool (one to two minutes lost each time, then a round that changed nothing); with this sentence none
    /// did, and every turn began with a tool call within seconds.
    /// </summary>
    internal const string ActFirst =
        "Act with tool calls. Do not write out analysis, a plan or a list of cases first: if you must reason, use at most two short sentences, then call a tool.";

    /// <summary>Renders the text this provider adds to the step's prompt, or an empty string when it adds none.</summary>
    protected abstract string Render(PlanStepPromptData data);

    /// <summary>The character position in the prompt text where the rendered text is inserted.</summary>
    protected abstract int Offset(PlanStepPromptData data, string text);

    /// <summary>Inserts the rendered text into the step's single user message before the model is called, and clears the stored data when this provider consumes it.</summary>
    protected override ValueTask<IEnumerable<ChatMessage>> InvokingCoreAsync(InvokingContext context,
        CancellationToken cancellationToken = default)
    {
        if (context.Session?.StateBag.TryGetValue(StateKey, out PlanStepPromptData? data) != true || data is null)
        {
            return ValueTask.FromResult(context.RequestMessages);
        }

        ChatMessage[] messages = context.RequestMessages.ToArray();
        // The wrapper sees this run's input before history is loaded. Preserve the message and content shape.
        if (messages.Length != 1 || messages[0].Role != ChatRole.User ||
            messages[0].Contents.Count != 1 || messages[0].Contents[0] is not TextContent)
        {
            throw new InvalidOperationException("An initial step prompt must be a single user text message.");
        }
        string original = messages[0].Text;
        string section = Render(data);
        if (section.Length == 0) return ValueTask.FromResult(context.RequestMessages);
        messages[0] = messages[0].Clone();
        messages[0].Contents = [new TextContent(original.Insert(Offset(data, original), section))];
        if (consumesContext)
        {
            // Materialize context before the inner agent can persist or serialize the session.
            context.Session.StateBag.TryRemoveValue(StateKey);
        }
        return ValueTask.FromResult<IEnumerable<ChatMessage>>(messages);
    }

    /// <summary>
    /// What is worth saying again to a model whose step failed, from the step and the failure: used by the first prompt of
    /// a fresh conversation and by every follow-up message of a round.
    /// </summary>
    internal static IEnumerable<string> RetryHints(PlanStep step, string failure) =>
        TestHints(step, failure).Concat(RunHints(failure));

    // The hints for the step's own test file, and for an expectation the code does not meet.
    private static IEnumerable<string> TestHints(PlanStep step, string failure)
    {
        // Measured: the hub's own test built "10:00 New York" as 10:00 UTC and expected "open"; two retries changed
        // the code, which was right, and never the test.
        if (step.Files.Any(file => file.Contains("test", StringComparison.OrdinalIgnoreCase) || file.Contains("spec", StringComparison.OrdinalIgnoreCase)))
        {
            yield return "This step writes its own test, so the test can be the mistake: for each failing test, compare what it " +
                "sets up and expects with this step's instructions before you change the code.";
        }

        // Measured: a model whose test expected a value its code did not give kept suspecting the test, and went looking
        // for an unrelated bug. For a step that writes no test, the expectation is the rule to fix.
        if (!step.Files.Any(file => file.Contains("test", StringComparison.OrdinalIgnoreCase) || file.Contains("spec", StringComparison.OrdinalIgnoreCase)) &&
            ShowsExpectedActualMismatch(failure))
        {
            yield return "A failing test that expects a result your code does not give means the rule in your code is wrong, not the test. " +
                "Do not decide that the test makes no sense because it disagrees with your current logic. Work out which rule makes " +
                "this test pass together with the tests that already pass (a result that differs between two inputs tells you where a " +
                "boundary lies, and a date or time in a test is a real input to handle), then change that rule.";
        }
    }

    // The hints for what the run printed: a crash while Node exits, a value that is undefined, a command that never finishes.
    private static IEnumerable<string> RunHints(string failure)
    {
        // Measured: two plans stopped on this Windows crash at node's exit. The models only edited the test around it, hid it,
        // or rewrote the file as a plain script.
        if (failure.Contains("UV_HANDLE_CLOSING", StringComparison.Ordinal))
        {
            yield return "The test run crashed while Node was exiting: a connection was still closing on Windows. " +
                "Make every test read or cancel each response body before its server is closed (await response.text() or " +
                "await response.json()). Close the server with await new Promise(resolve => server.close(resolve)) after the last " +
                "request has finished, in an after() hook or a finally block. Create no timers and no AbortSignal.timeout, do not " +
                "use process.exit, and keep the tests written as test('name', ...) so the runner still counts them.";
        }

        // Measured: a step's own test read a property of a value that was undefined, and the model blamed the other
        // module for five rounds and never checked what the test actually received or waited on.
        if (failure.Contains("Cannot read properties of undefined", StringComparison.Ordinal) ||
            failure.Contains("Cannot read property", StringComparison.Ordinal))
        {
            yield return "The failing line reads a property of a value that is undefined. Before you change any other file, find " +
                "where that value comes from in the test and in the code it calls, and check what it really is: an event's payload " +
                "is only given to a listener that was registered before the call that emits it, so register the wait first " +
                "(const done = once(emitter, 'name'); await call(); await done), or collect events in an array; a wait set up " +
                "after the event has fired never finishes. Print the value to see it.";
        }

        if (failure.Contains("too long to finish", StringComparison.OrdinalIgnoreCase))
        {
            yield return "Your last reply took too long to write and was lost. Write less in each call: one short file or a few " +
                "functions per write_file, then add the rest to it with edit_file.";
        }
        else if (failure.Contains("timeout", StringComparison.OrdinalIgnoreCase) ||
            failure.Contains("ran out of time", StringComparison.OrdinalIgnoreCase))
        {
            yield return "A command that never finishes usually means something keeps the process alive: a timer (setInterval), " +
                "an open server or socket, a background thread, a watch mode. Find and remove or release that.";
        }
    }

    // Test runners and assertion libraries print an expected and an actual value for a mismatch; these are the words
    // they use for it. Case is ignored because runners differ in how they capitalise them.
    private static bool ShowsExpectedActualMismatch(string failure) =>
        new[] { "expected", "assertionerror", "!==", "to equal", "toBe(", "assert." }
            .Any(word => failure.Contains(word, StringComparison.OrdinalIgnoreCase));
}
