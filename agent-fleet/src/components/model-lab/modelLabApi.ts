import { getJson, getResponse, sendJson } from "../shared/apiClient";
import type { SessionSummary } from "@/wire/session";
import type {
  ModelLabAsk,
  ModelLabDatasetLengths,
  ModelLabReadiness,
  DatasetCreateRequest,
  DatasetPreview,
  DatasetPreviewRequest,
  ModelLabBase,
  ModelLabComparison,
  ModelLabComparisonRequest,
  ModelLabDataset,
  ModelLabMachine,
  ModelLabSourceSettings,
  ModelLabStatus,
  ModelLabVariant,
  ModelLabRuntimeCheck,
  ModelLabRuntimeReleases,
  ModelLabRuntimeUpdate,
  ModelLabTrainingBases,
  ModelLabTrainingJob,
  ModelLabTrainingRequest,
  ModelLabVariantRequest,
} from "@/wire/modelLab";

/** One call's result: the data, or the message to show. The message is the backend's own when it gave one. */
export type LabResult<T> = { ok: true; data: T } | { ok: false; message: string };

const ROOT = "/api/model-lab";

/** Sends one call to the model lab proxy and reads the answer: the data, or the backend's error message. */
async function call<T>(path: string, method: "GET" | "POST" | "PUT" | "DELETE", body?: unknown): Promise<LabResult<T>> {
  let response: Response;
  try {
    response = method === "GET" ? await getResponse(`${ROOT}${path}`, { cache: "no-store" }) : await sendJson(`${ROOT}${path}`, method, body);
  } catch {
    return { ok: false, message: "The request could not be sent. Check that the fleet is running." };
  }
  if (response.status === 204) return { ok: true, data: undefined as T };
  let payload: unknown = null;
  try {
    payload = await response.json();
  } catch {
    payload = null;
  }
  if (!response.ok) {
    const message = (payload as { error?: unknown } | null)?.error;
    return { ok: false, message: typeof message === "string" ? message : `The request failed with status ${response.status}.` };
  }
  return { ok: true, data: payload as T };
}

/** The text machines, each with the model it serves. */
export async function listMachines(): Promise<LabResult<ModelLabMachine[]>> {
  const result = await call<{ machines: ModelLabMachine[] }>("/machines", "GET");
  return result.ok ? { ok: true, data: result.data.machines } : result;
}

/** The models a machine has installed, by name. */
export async function listModels(node: string): Promise<LabResult<string[]>> {
  const result = await call<{ models: string[] }>(`/models?node=${encodeURIComponent(node)}`, "GET");
  return result.ok ? { ok: true, data: result.data.models } : result;
}

/** An installed model's system prompt, parameters, capabilities and settings table. */
export function readBase(node: string, model: string): Promise<LabResult<ModelLabBase>> {
  return call<ModelLabBase>(`/base?node=${encodeURIComponent(node)}&model=${encodeURIComponent(model)}`, "GET");
}

/** The variants the lab has made. */
export async function listVariants(): Promise<LabResult<ModelLabVariant[]>> {
  const result = await call<{ variants: ModelLabVariant[] }>("/variants", "GET");
  return result.ok ? { ok: true, data: result.data.variants } : result;
}

/** Makes a variant from an installed model. */
export function createVariant(request: ModelLabVariantRequest): Promise<LabResult<ModelLabVariant>> {
  return call<ModelLabVariant>("/variants", "POST", request);
}

/** Deletes a variant, from the machine and from the lab's records. */
export function deleteVariant(id: string): Promise<LabResult<void>> {
  return call<void>(`/variants/${encodeURIComponent(id)}`, "DELETE");
}

/** The source folder setting: the Fleet source checkout the comparisons run from, or null when it is not set yet. */
export function readSource(): Promise<LabResult<ModelLabSourceSettings>> {
  return call<ModelLabSourceSettings>("/settings", "GET");
}

/** Saves the source folder. The backend checks that it exists and holds the candidate script, and says so when it does not. */
export function saveSource(sourceDir: string): Promise<LabResult<ModelLabSourceSettings>> {
  return call<ModelLabSourceSettings>("/settings", "PUT", { sourceDir });
}

/** The benchmark task ids in the source folder. */
export async function listTasks(): Promise<LabResult<string[]>> {
  const result = await call<{ tasks: string[] }>("/tasks", "GET");
  return result.ok ? { ok: true, data: result.data.tasks } : result;
}

/** Starts a comparison. The backend answers with the comparison as it starts, or refuses with a reason. */
export function startComparison(request: ModelLabComparisonRequest): Promise<LabResult<ModelLabComparison>> {
  return call<ModelLabComparison>("/comparisons", "POST", request);
}

/** The comparisons, newest first. */
export async function listComparisons(): Promise<LabResult<ModelLabComparison[]>> {
  const result = await call<{ comparisons: ModelLabComparison[] }>("/comparisons", "GET");
  return result.ok ? { ok: true, data: result.data.comparisons } : result;
}

/** One comparison with its progress or results. */
export function readComparison(id: string): Promise<LabResult<ModelLabComparison>> {
  return call<ModelLabComparison>(`/comparisons/${encodeURIComponent(id)}`, "GET");
}

/** Asks a running comparison to stop. */
export function stopComparison(id: string): Promise<LabResult<ModelLabComparison>> {
  return call<ModelLabComparison>(`/comparisons/${encodeURIComponent(id)}/stop`, "POST");
}

/** The base models the training runner can start from, and whether this computer can run it. */
export function listTrainingBases(): Promise<LabResult<ModelLabTrainingBases>> {
  return call<ModelLabTrainingBases>("/training/bases", "GET");
}

/** The saved chats, newest first, from the same list the chat's sidebar reads. They are the only chat source a dataset can use. */
export async function listSavedChats(): Promise<LabResult<SessionSummary[]>> {
  const result = await getJson<SessionSummary[]>("/api/sessions");
  return result.ok ? { ok: true, data: result.data } : { ok: false, message: result.error || "The saved chats could not be read." };
}

/** Reads the examples a file and picked chats give. Nothing is saved. */
export function previewDataset(request: DatasetPreviewRequest): Promise<LabResult<DatasetPreview>> {
  return call<DatasetPreview>("/datasets/preview", "POST", request);
}

/** Saves a dataset from the same input as the preview, with the examples removed and the flagged ones to include. */
export function saveDataset(request: DatasetCreateRequest): Promise<LabResult<ModelLabDataset>> {
  return call<ModelLabDataset>("/datasets", "POST", request);
}

/** The saved datasets, newest first. */
export async function listDatasets(): Promise<LabResult<ModelLabDataset[]>> {
  const result = await call<{ datasets: ModelLabDataset[] }>("/datasets", "GET");
  return result.ok ? { ok: true, data: result.data.datasets } : result;
}

/** Deletes a saved dataset and its file. */
export function deleteDataset(id: string): Promise<LabResult<void>> {
  return call<void>(`/datasets/${encodeURIComponent(id)}`, "DELETE");
}

/** Starts a training job. The backend answers with the job as it starts, or refuses with a reason. */
export function startTraining(request: ModelLabTrainingRequest): Promise<LabResult<ModelLabTrainingJob>> {
  return call<ModelLabTrainingJob>("/training", "POST", request);
}

/** The training jobs, newest first. */
export async function listTrainingJobs(): Promise<LabResult<ModelLabTrainingJob[]>> {
  const result = await call<{ jobs: ModelLabTrainingJob[] }>("/training", "GET");
  return result.ok ? { ok: true, data: result.data.jobs } : result;
}

/** One training job, read by id: the cheap way to follow a running job without reading the whole list. */
export function readTrainingJob(id: string): Promise<LabResult<ModelLabTrainingJob>> {
  return call<ModelLabTrainingJob>(`/training/${encodeURIComponent(id)}`, "GET");
}

/** Asks a running training job to stop. */
export function stopTraining(id: string): Promise<LabResult<ModelLabTrainingJob>> {
  return call<ModelLabTrainingJob>(`/training/${encodeURIComponent(id)}/stop`, "POST");
}

/** Adds the finished models of an ended job to Ollama that it did not take before. It goes on in the background. */
export function registerTraining(id: string): Promise<LabResult<ModelLabTrainingJob>> {
  return call<ModelLabTrainingJob>(`/training/${encodeURIComponent(id)}/register`, "POST");
}

/** Deletes a training job and the models it made, from the machine and from the lab's records. */
export function deleteTraining(id: string): Promise<LabResult<void>> {
  return call<void>(`/training/${encodeURIComponent(id)}`, "DELETE");
}

/** What must be in order before this job can start: the same checks the start makes. Nothing is started or unloaded by asking. */
export function readReadiness(request: ModelLabTrainingRequest): Promise<LabResult<ModelLabReadiness>> {
  return call<ModelLabReadiness>("/training/ready", "POST", request);
}

/** Starts asking a finished job's models one question. Takes a minute or more: each model is loaded for it. */
export function askTrainingModels(id: string, question: string): Promise<LabResult<ModelLabAsk>> {
  return call<ModelLabAsk>(`/training/${encodeURIComponent(id)}/ask`, "POST", { question });
}

/** The last question put to a job's models with the answers so far, or null when none was asked since the backend started. */
export async function readTrainingAsk(id: string): Promise<LabResult<ModelLabAsk | null>> {
  const result = await call<{ ask: ModelLabAsk | null }>(`/training/${encodeURIComponent(id)}/ask`, "GET");
  return result.ok ? { ok: true, data: result.data.ask } : result;
}

/** The length of every example of a saved dataset. */
export function readDatasetLengths(id: string): Promise<LabResult<ModelLabDatasetLengths>> {
  return call<ModelLabDatasetLengths>(`/datasets/${encodeURIComponent(id)}/lengths`, "GET");
}

/** Asks PyPI for the newest releases and reads what is installed. Only the person's check asks; nothing polls this. */
export function checkRuntime(): Promise<LabResult<ModelLabRuntimeCheck>> {
  return call<ModelLabRuntimeCheck>("/training/runtime/check", "POST");
}

/** The latest environment update, or null when none has been made. */
export async function readRuntimeUpdate(): Promise<LabResult<ModelLabRuntimeUpdate | null>> {
  const result = await call<{ update: ModelLabRuntimeUpdate | null }>("/training/runtime/update", "GET");
  return result.ok ? { ok: true, data: result.data.update } : result;
}

/** Starts an update to the given releases. The backend answers with the update as it starts, or refuses with a reason. */
export function startRuntimeUpdate(releases: ModelLabRuntimeReleases): Promise<LabResult<ModelLabRuntimeUpdate>> {
  return call<ModelLabRuntimeUpdate>("/training/runtime/update", "POST", {
    unslothVersion: releases.unsloth,
    unslothZooVersion: releases.unslothZoo,
  });
}

/** Asks the running update to stop. Refused once it is switching to the new environment. */
export function stopRuntimeUpdate(): Promise<LabResult<ModelLabRuntimeUpdate>> {
  return call<ModelLabRuntimeUpdate>("/training/runtime/update/stop", "POST");
}

/** Makes the earlier environment the current one again. Answers with the version now in use. */
export function rollbackRuntime(): Promise<LabResult<{ version: string }>> {
  return call<{ version: string }>("/training/runtime/rollback", "POST");
}

/** Whether the lab is busy with a long job, and why. An older backend without this route answers with a failure. */
export function readLabStatus(): Promise<LabResult<ModelLabStatus>> {
  return call<ModelLabStatus>("/status", "GET");
}
