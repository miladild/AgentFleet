import { roleOf } from "../shared/visionPresentation";
import type { FleetConfigNode } from "./configTypes";
import { NAME_PATTERN } from "./configConstants";

/** The first free name of the form worker<number>. */
export function suggestMachineName(nodes: FleetConfigNode[]): string {
  let n = nodes.length;
  while (nodes.some((node) => node.name === `worker${n}`)) n++;
  return `worker${n}`;
}

/** The first problem with a new machine, or null when it can be added. The name is already trimmed. */
export function addMachineProblem(
  { name, url, model, role }: { name: string; url: string; model: string; role: string },
  nodes: FleetConfigNode[],
): string | null {
  if (!NAME_PATTERN.test(name)) return "Name: 1 to 32 lowercase letters, digits or hyphens, for example worker1.";
  if (nodes.some((node) => node.name === name)) return `There is already a machine called ${name}.`;
  if (!model) return "Pick the model this machine should serve.";
  if (nodes.some((node) => node.url === url && node.model === model && roleOf(node) === role)) {
    return "That machine already serves this model in this role.";
  }
  return null;
}
