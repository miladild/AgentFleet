// A fleet of four machines for the machines panel: this computer, a worker shared by a text and a turned-off vision entry,
// a worker without an SSH workspace, and one that does not answer while its hardware is still being read.

const GIB = 1024 ** 3;

const model = (name: string, gb: number, usedBy: string[] = [], parameterSize = "14B", quantization = "Q4_K_M") => ({
  name,
  sizeBytes: Math.round(gb * GIB),
  parameterSize,
  quantization,
  family: "qwen",
  usedBy,
});

const node = (name: string, modelName: string, extra: Partial<{ tier: string | null; vision: boolean; fallback: boolean; turnedOff: boolean }> = {}) => ({
  name,
  model: modelName,
  tier: "standard",
  vision: false,
  fallback: false,
  turnedOff: false,
  ...extra,
});

export const machinesStatus = {
  mode: "conservative",
  planMode: false,
  nodes: [
    { name: "hub", model: "model-x", ready: true, reachable: true },
    { name: "worker-a", model: "model-y", ready: true, reachable: true },
    { name: "eyes", model: "model-v", ready: false, reachable: false, reason: "turned_off" },
    { name: "worker-b", model: "model-z", ready: true, reachable: true },
    { name: "worker-c", model: "model-w", ready: false, reachable: false },
  ],
  recentActivity: [],
};

export const machinesInventory = {
  checkedAtUtc: "2026-12-20T09:00:00Z",
  machines: [
    {
      id: "hub",
      nodes: [node("hub", "model-x", { tier: "heavy", fallback: true })],
      thisComputer: true,
      api: "ollama",
      turnedOff: false,
      reachable: true,
      modelsProblem: null,
      models: [
        model("example-hub/Some-Long-Model-Name-70B-Instruct-GGUF:Q4_K_M", 42.5, [], "70.6B"),
        model("model-x", 18.6, ["hub"], "30.5B"),
        model("coder:14b", 9.0),
        model("small:4b", 2.5, [], "4B"),
      ],
      missing: [],
      hardware: {
        state: "known", source: "this-computer", os: "windows",
        gpus: [{ name: "Example GPU 16G", vramGb: 16 }], vramGb: 16, ramGb: 63.7, reason: null, checkedAtUtc: "2026-12-20T09:00:00Z",
      },
    },
    {
      id: "worker-a",
      nodes: [node("worker-a", "model-y"), node("eyes", "model-v", { tier: null, vision: true, turnedOff: true })],
      thisComputer: false,
      api: "ollama",
      turnedOff: false,
      reachable: true,
      modelsProblem: null,
      models: [
        model("huge:120b", 45, [], "120B"),
        model("mid-moe:35b", 21.4, [], "35B"),
        model("model-y", 6.6, ["worker-a"], "8B"),
        model("tiny:1b", 0.8, [], "1B"),
      ],
      missing: [{ node: "eyes", model: "model-v" }],
      hardware: {
        state: "known", source: "ssh", os: "windows",
        gpus: [{ name: "Example GPU 8G", vramGb: 8 }], vramGb: 8, ramGb: 31.9, reason: null, checkedAtUtc: "2026-12-20T09:00:00Z",
      },
    },
    {
      id: "worker-b",
      nodes: [node("worker-b", "model-z", { tier: "light" })],
      thisComputer: false,
      api: "ollama",
      turnedOff: false,
      reachable: true,
      modelsProblem: null,
      models: [model("model-z", 5.6, ["worker-b"], "9B"), model("other:4b", 3.1, [], "4B")],
      missing: [],
      hardware: {
        state: "unknown", source: null, os: null, gpus: [], vramGb: null, ramGb: null,
        reason: "No SSH workspace is set for this machine, so its graphics card and memory are not read.", checkedAtUtc: null,
      },
    },
    {
      id: "worker-c",
      nodes: [node("worker-c", "model-w")],
      thisComputer: false,
      api: "ollama",
      turnedOff: false,
      reachable: false,
      modelsProblem: "Ollama did not answer within 5 seconds.",
      models: null,
      missing: [],
      hardware: { state: "checking", source: "ssh", os: null, gpus: [], vramGb: null, ramGb: null, reason: "Reading the graphics card and memory.", checkedAtUtc: null },
    },
  ],
};
