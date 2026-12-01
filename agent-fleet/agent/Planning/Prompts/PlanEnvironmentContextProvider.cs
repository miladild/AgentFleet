using System.Text;

namespace AgentFleet;

internal sealed class PlanEnvironmentContextProvider : PlanStepPromptProvider
{
    protected override int Offset(PlanStepPromptData data, string text) => data.Parts.Role.Length;

    // A worker that never learns the project keeps its own guess about the rules; naming the notes lets it check them.
    private static void AppendProjectDocuments(StringBuilder text, PlanRecord plan)
    {
        IReadOnlyList<string> documents = PlanProjectDocuments.Find(plan.WorkingDirectory);
        if (documents.Count > 0)
        {
            text.AppendLine("Project documents (read the part about this step with read_file before you change code; they may state rules the tests only sample): " +
                string.Join(", ", documents) + ".");
        }
    }

    // A small model asked for a new test without an example of this project's tests wrote placeholders; naming
    // the existing ones lets it copy their setup and their real assertions.
    private static void AppendExistingTests(StringBuilder text, PlanStepPromptData data)
    {
        PlanRecord plan = data.Plan;
        if (!string.Equals(data.Step.Kind, "tests", StringComparison.Ordinal) || plan.WorkingDirectory is null)
        {
            return;
        }

        IReadOnlyList<string> existing = PlanExistingTests.Find(plan.WorkingDirectory, data.Step.Files);
        if (existing.Count > 0)
        {
            text.AppendLine("Existing tests (read one with read_file and write the new test the same way: same imports, same setup, " +
                "calling the real code and asserting on its real result): " + string.Join(", ", existing) + ".");
        }
    }

    // Keep the actual worker OS and shell visible: Windows OpenSSH defaults to PowerShell 5.1, while command
    // chains use cmd.exe; Linux worker commands run in bash.
    private static void AppendShell(StringBuilder text, bool workerWorkspace, string? workerPlatform)
    {
        string shell = workerWorkspace
            ? string.Equals(workerPlatform, "windows", StringComparison.OrdinalIgnoreCase)
                ? "Windows PowerShell 5.1 for ordinary commands; && and || chains use cmd.exe"
                : "bash on Linux (to discard output use /dev/null; there is no nul)"
            : HubPlatform.ShellDescription;
        text.AppendLine($"run_command runs in the project folder unless you give another, with {shell}" +
                        (workerWorkspace ? "." : OperatingSystem.IsWindows() ? ": head, tail, grep and PowerShell commands such as Select-Object do not exist there." : ".") +
                        " Never install anything globally; the project's own tools are in its node_modules, virtual environment or equivalent.");
    }

    protected override string Render(PlanStepPromptData data)
    {
        PlanRecord plan = data.Plan;
        bool workerWorkspace = data.WorkerWorkspace;
        var text = new StringBuilder();
        text.AppendLine("Unattended plan capability rules: use only local project tools and checks. External web/HTTP, MCP/custom tools, remote commands, publishing/deploying, repository history changes, and commands that escape the workspace are blocked at execution time. Do not retry a blocked capability through another tool.");
        text.AppendLine();
        text.AppendLine($"Overall goal: {plan.Goal}");
        AppendProjectDocuments(text, plan);
        AppendExistingTests(text, data);
        if (!workerWorkspace && plan.WorkingDirectory is not null)
        {
            text.AppendLine($"Project folder: {plan.WorkingDirectory}");
        }

        AppendShell(text, workerWorkspace, data.WorkerPlatform);
        foreach (string assumption in plan.Assumptions)
        {
            text.AppendLine($"Assumption: {assumption}");
        }

        List<PlanStep> done = plan.Steps.Where(candidate => candidate.IsDone).ToList();
        if (done.Count > 0)
        {
            text.AppendLine();
            text.AppendLine("Already done in earlier steps:");
            foreach (PlanStep earlier in done)
            {
                text.AppendLine($"- {earlier.Id}. {earlier.Title}{(string.IsNullOrWhiteSpace(earlier.Note) ? string.Empty : $": {earlier.Note}")}");
            }
        }

        return text.ToString();
    }
}
