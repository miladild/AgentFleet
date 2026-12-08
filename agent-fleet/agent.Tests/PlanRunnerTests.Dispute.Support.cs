using System.Security.Cryptography;
using System.Text;

namespace AgentFleet.Tests;

// Runner-level tests of a dispute: the model says a frozen test is wrong. The dispute is written to the run log, the test is
// never changed, and a step that cannot pass names the disputed test in its park text. Every run has a hard time limit, so a
// loop fails with a timeout, not a hang.
public abstract partial class PlanRunnerTestBase
{
    internal const string LimitTestFile = "tests/LimitTests.cs";
    internal const string WrongTest = "public class LimitTests\n{\n    [Fact]\n    public void rejects_zero() { Assert.Equal(1, Limit.Check(0)); }\n}\n";
    internal static readonly TimeSpan DisputeTimeLimit = TimeSpan.FromSeconds(60);

    internal static readonly AgentToolCall DisputeCall = new("dispute_test", new Dictionary<string, string?>
    {
        ["tests"] = "rejects_zero",
        ["reason"] = "the test expects zero to be accepted, but the task says zero is refused"
    });

    internal static string Sha256Upper(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    // The worker's own tool calls are not seen by the runner's conversation sessions, so the review goes to the auditor side of
    // the fake (a session opened with a role), and everything else (the tests writer too) is an ordinary step conversation.
    internal sealed class DisputeAgent(FakeStepAgent inner) : IStepAgent
    {
        public Task<StepAgentReply> RunStepAsync(string prompt, string tier, CancellationToken token) => inner.RunStepAsync(prompt, tier, token);
        public IStepSession OpenSession() => inner.OpenSession();
        public IStepSession OpenSession(string? role) =>
            role is PlanRunnerToolPolicy.StepReviewRole ? inner.OpenSession(role) : inner.OpenSession();
    }

    // The tests step writes the test file first (testFile). Then the implementer writes the code each message, and the model
    // disputes the test in the messages that disputeAt names (the message index in the implementer's conversation: 0 is the first).
    internal static FakeStepAgent DisputingImplementer(string project, Func<int, bool> disputeAt, string testFile = WrongTest)
    {
        int calls = 0;
        return new FakeStepAgent((_, _, _) =>
        {
            if (calls++ == 0) WriteProjectFile(project, LimitTestFile, testFile);
            else WriteProjectFile(project, "src/limit.cs", $"version {calls}\n");
            return Task.FromResult("Done.");
        })
        {
            CallsOf = call => call.Session == 1 && disputeAt(call.Message) ? [DisputeCall] : []
        };
    }

    // The check passes only once the test file holds the marker, which no model in these tests writes.
    internal static Func<string, string> CheckReadsTheTestFile(string project, string passMarker) => command =>
        command == "dotnet test"
            ? File.ReadAllText(Path.Combine(project, "tests", "LimitTests.cs")).Contains(passMarker, StringComparison.Ordinal) ? TestsPassOutput : TestsFailOutput
            : BuildPassOutput;

    // The step's worker, and a second worker of the same tier that may review the step (a reviewer is never the machine that wrote the code).
    internal (PlanRecord Plan, FleetOptions Options, FleetHealthMonitor Health) DisputePlan(string project, params PlanStepInput[] steps)
    {
        var worker = new FleetNodeConfig("worker-a", "http://worker.example.test/v1", "m", "worker", "standard",
            Workspace: new FleetWorkerWorkspaceConfig("worker.example.test", "worker", "C:/fleet-test/worker-key.pem",
                "SHA256:synthetic-host-key", "/tmp/fleet-test/workspaces", "linux"));
        var reviewer = new FleetNodeConfig("worker-b", "http://reviewer.example.test/v1", "m", "worker", "standard");
        FleetOptions options = OptionsWithNodes(worker, reviewer);
        var health = new FleetHealthMonitor(options, TestHttpClientFactory.Healthy());
        PlanRecord plan = NewPlan(steps);
        plan = Store.Update(plan.Id, current => current with { WorkingDirectory = project })!;
        for (int id = 1; id <= steps.Length; id++)
        {
            plan = Store.SelectMachine(plan.Id, id, "worker-a", out string? selectionError)!;
            Assert.Null(selectionError);
        }

        plan = Store.Approve(plan.Id, autoRetries: 0)!;
        return (plan, options, health);
    }

    // Runs one test against a new git project and removes the project afterwards, even when the test fails.
    internal static Task WithGitProjectAsync(Func<string, Task> test) => ScratchProject.WithGitProjectAsync(test);

    // A workspace manager with no recovery to do, for a test whose worker never needs one.
    internal static FakeWorkerWorkspaceManager NoWorkspaceRecovery() => new(NothingToRecover);

    // The usual dispute plan: a tests step first, then the implementation step that runs the tests.
    internal (PlanRecord Plan, FleetOptions Options, FleetHealthMonitor Health) DisputeWithTests(string project) =>
        DisputePlan(project, TestsStep(), ImplementationStep("dotnet test"));
}
