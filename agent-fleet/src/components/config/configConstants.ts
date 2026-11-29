
// One dropdown covers both fields the backend stores: vision nodes have no tier.
export const NODE_ROLES: { value: string; label: string; hint: string }[] = [
  { value: "heavy", label: "Heavy", hint: "hard work, planning" },
  { value: "standard", label: "Standard", hint: "ordinary coding, plan steps" },
  { value: "light", label: "Light", hint: "quick questions, trivial edits" },
  { value: "vision", label: "Vision", hint: "reads images and screenshots" },
];

export const STYLE_LEVELS = ["off", "lite", "full", "ultra"] as const;

export const NAME_PATTERN = /^[a-z0-9][a-z0-9-]{0,31}$/;

export const unreachableHint =
  "Check that Ollama is running on that machine and listening on the network (OLLAMA_HOST=0.0.0.0), and that its firewall lets this machine in. scripts/Setup-Worker.ps1 (Windows) or scripts/setup-worker.sh (Linux) set both up.";
