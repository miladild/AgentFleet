namespace AgentFleet;

/// <summary>
/// How the plan tools check a proposal: whether a check's program is installed (null looks it up on PATH), whether steps run in
/// worker workspaces, and the test-first setting.
/// </summary>
internal sealed record PlanToolsOptions(
    Func<string, bool>? ProgramExists = null,
    bool WorkerWorkspacesEnabled = false,
    TestFirstMode TestFirst = TestFirstMode.Off);
