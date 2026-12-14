/** The model lab's answers from the backend, as the web UI reads them (see agent/Api/ModelLabEndpoints.cs). */

/** A text machine and the model it is set to serve. */
export type ModelLabMachine = { node: string; model: string };

/** The kinds of setting: a decimal, a whole number, the system prompt text, or a list of text entries. */
export type ModelLabSettingKind = "number" | "integer" | "text" | "list";

/** One setting in the lab's table: whether plan runs pick it up, and the plain reason. */
export type ModelLabSettingView = {
  name: string;
  kind: ModelLabSettingKind;
  affectsPlanRuns: boolean;
  note: string;
};

/** An installed model: its system prompt and parameters as Ollama holds them, its capabilities, and the settings table. */
export type ModelLabBase = {
  node: string;
  model: string;
  system: string | null;
  parameters: Record<string, unknown>;
  capabilities: string[];
  settings: ModelLabSettingView[];
};

/** A settings variant the lab made from an installed model. */
export type ModelLabVariant = {
  id: string;
  name: string;
  node: string;
  baseModel: string;
  kind: string;
  parameters: Record<string, unknown>;
  system: string | null;
  createdUtc: string;
  toolsSupported: boolean;
};

/** The body of a request to create a variant. Only the settings the user changed are in `parameters`. */
export type ModelLabVariantRequest = {
  node: string;
  baseModel: string;
  name: string;
  parameters?: Record<string, unknown>;
  system?: string;
};
