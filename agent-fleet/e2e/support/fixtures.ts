export const baseConfig = {
  version: "fixture-version-1",
  defaultContextLength: 32768,
  triageModel: "model-triage",
  nodes: [
    {
      name: "hub",
      url: "http://hub.example.test/v1",
      model: "model-x",
      purpose: "hard work",
      tier: "heavy",
      vision: false,
      fallback: true,
      caveman: "off",
      ponytail: "off",
    },
    {
      name: "worker-a",
      url: "http://worker-a.example.test/v1",
      model: "model-y",
      purpose: "worker",
      tier: "standard",
      vision: false,
      fallback: false,
      caveman: "off",
      ponytail: "off",
    },
  ],
  tools: {},
  mcpServers: {},
  mcpStatus: [],
};

export const contextFixture = {
  context: {
    id: "e2e-context",
    title: "Keep errors visible",
    eventCount: 2,
    messageCount: 1,
    updatedAtUtc: "2026-09-27T00:00:00.000Z",
  },
  recentEvents: [
    {
      id: 1,
      taskId: "task-1",
      kind: "error",
      actor: "agent",
      node: "hub",
      atUtc: "2026-09-27T00:00:00.000Z",
      payload: { source: "stream", message: "Model disconnected", partialOutput: "I started the fix" },
      pinned: false,
    },
    {
      id: 2,
      taskId: "task-1",
      kind: "verification",
      actor: "agent",
      node: "worker1",
      atUtc: "2026-09-27T00:01:00.000Z",
      payload: { passed: true, command: "npm test", exitCode: 0 },
      pinned: false,
    },
  ],
  handoffs: [
    {
      id: "handoff-1",
      createdAtUtc: "2026-09-27T00:02:00.000Z",
      envelope: {
        fromAgent: "hub",
        toAgent: "worker1",
        goal: "Keep errors visible",
        currentTask: "Recover from the model disconnect",
        nextAction: "Retry with fallback using the recorded partial output.",
        completionCondition: "The change builds and tests pass.",
        completedWork: ["Started the fix"],
        verificationEvidence: ["npm test passed"],
      },
    },
  ],
  artifacts: [],
  latestCheckpoint: null,
  latestSummary: null,
  preview: {
    text: "Earlier agent error: Model disconnected. Partial output: I started the fix.",
    eventIds: [1, 2],
    artifactIds: [],
    wasTruncated: false,
  },
  pinned: [],
};

export const reroutePlanId = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
export const ladderPlanId = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
export const parkedPlanId = "cccccccccccccccccccccccccccccccc";
