namespace AgentFleet;

/// <summary>The chat approvals a tool call may wait on, with the approval level the config currently sets (read at each call).</summary>
internal sealed record ChatApprovalPolicy(ChatApprovals Approvals, Func<string>? ModeOf);
