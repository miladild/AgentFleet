import type { FleetConfigData, FleetConfigNode, TestWriterInfo } from "@/wire/config";

/** The select value that saves no setting (null), so the built-in default applies. */
export const TEST_WRITER_DEFAULT_VALUE = "";

/** The word for the automatic writer, as the config spells it. */
export const TEST_WRITER_AUTO = "auto";

/** The word for the step's own machine, as the config spells it. */
export const TEST_WRITER_STEP = "step";

/** The default the backend uses when it does not report one (older backends): automatic. */
const FALLBACK_DEFAULT = TEST_WRITER_AUTO;

/** One choice of the test writer select. */
export type TestWriterOption = { value: string; label: string };

/** A choice in plain words: "Automatic", "The step's own machine" or the node's name. */
export function testWriterLabel(value: string): string {
  if (value === TEST_WRITER_AUTO) return "Automatic";
  if (value === TEST_WRITER_STEP) return "The step's own machine";
  return value;
}

/**
 * The choices of the select: first the default (saved as null), marked "(default)", then automatic and the step's own machine
 * when they are not the default, then each configured non-vision node that is not the default.
 */
export function testWriterOptions(nodes: Pick<FleetConfigNode, "name" | "vision">[], defaultWriter: string = FALLBACK_DEFAULT): TestWriterOption[] {
  const options: TestWriterOption[] = [{ value: TEST_WRITER_DEFAULT_VALUE, label: `${testWriterLabel(defaultWriter)} (default)` }];
  for (const word of [TEST_WRITER_AUTO, TEST_WRITER_STEP]) {
    if (word !== defaultWriter) options.push({ value: word, label: testWriterLabel(word) });
  }
  for (const node of nodes) {
    if (!node.vision && node.name && node.name !== defaultWriter) options.push({ value: node.name, label: node.name });
  }
  return options;
}

/**
 * The choices for the draft: testWriterOptions, plus the saved setting when it is not among them (a word saved explicitly that
 * is also the default, or a machine no longer configured), so the select always shows what is saved.
 */
export function testWriterChoices(draft: Pick<FleetConfigData, "plan" | "nodes" | "testWriter">): TestWriterOption[] {
  const options = testWriterOptions(draft.nodes, draft.testWriter?.default);
  const selected = selectedTestWriter(draft);
  if (options.some((option) => option.value === selected)) return options;
  const known = selected === TEST_WRITER_AUTO || selected === TEST_WRITER_STEP || draft.nodes.some((node) => node.name === selected && !node.vision);
  return [...options, { value: selected, label: known ? testWriterLabel(selected) : `${selected} (not configured)` }];
}

/** The select's value for the draft: the saved setting, or the default value when none is saved. */
export function selectedTestWriter(draft: Pick<FleetConfigData, "plan">): string {
  return draft.plan?.testWriterNode?.trim() || TEST_WRITER_DEFAULT_VALUE;
}

/** The draft with the test writer set; the default value saves null, which means the built-in default. */
export function withTestWriter(draft: FleetConfigData, value: string): FleetConfigData {
  const testWriterNode = value === TEST_WRITER_DEFAULT_VALUE ? null : value;
  return { ...draft, plan: { ...(draft.plan ?? {}), testWriterNode } };
}

/** What the automatic writer picks now, in plain words. */
export function automaticText(info: Pick<TestWriterInfo, "automatic"> | undefined): string {
  if (!info) return "Automatic: the hub when hub use is allowed, else another heavy machine, else the step's own machine.";
  const { hub, heavyNode, hubAllowed } = info.automatic;
  const instead = heavyNode ? `${heavyNode}, the other heavy machine,` : "the step's own machine";
  if (!hub) return "Automatic now means the step's own machine writes the tests: no hub is configured.";
  if (hubAllowed) {
    return `Automatic now means ${hub} (the hub) writes the tests, because Hub mode is Aggressive. A plan whose recovery scope keeps work off the hub uses ${instead} instead.`;
  }
  return heavyNode
    ? `Automatic now means ${heavyNode} writes the tests: Hub mode is Conservative, so the hub does not, and ${heavyNode} is the other heavy machine.`
    : "Automatic now means the step's own machine writes the tests: Hub mode is Conservative, so the hub does not, and there is no other heavy machine.";
}

/** The line that says which writer the saved config uses and where that comes from. */
export function testWriterInEffectText(info: Pick<TestWriterInfo, "inEffect"> | undefined): string {
  if (!info) return "Not known yet.";
  const source = info.inEffect.source === "setting" ? "this setting" : "default";
  return `In effect now: ${testWriterLabel(info.inEffect.value)} (${source}).`;
}

/** A message when the draft names a writer that is not a word or a configured non-vision node; null when it is fine. */
export function testWriterError(draft: Pick<FleetConfigData, "plan" | "nodes">): string | null {
  const value = selectedTestWriter(draft);
  if (value === TEST_WRITER_DEFAULT_VALUE || value === TEST_WRITER_AUTO || value === TEST_WRITER_STEP) return null;
  if (draft.nodes.some((node) => node.name === value && !node.vision)) return null;
  return `The test writer ${value} is not a configured machine that can write code: pick another one or Automatic.`;
}
