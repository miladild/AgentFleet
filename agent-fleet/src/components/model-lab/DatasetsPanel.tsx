"use client";

import { useState, type ChangeEvent } from "react";
import type { DatasetExample, DatasetPreview, ModelLabDataset } from "@/wire/modelLab";
import type { SessionSummary } from "@/wire/session";
import { Button } from "../ui/Button";
import { Pill } from "../ui/Badge";
import { cx } from "../ui/cx";
import {
  buildSaveRequest,
  canPreview,
  canSave,
  CHAT_SOURCE_NOTE,
  FLAG_NOTE,
  isFlagged,
  isKept,
  keptCount,
  MAX_FILE_BYTES,
  nameProblem,
  pageOf,
  type ReviewState,
  SAVE_NOTE,
  smallSetWarning,
  sourceText,
  toggleChat,
} from "./datasetModel";
import { deleteDataset, listDatasets, listSavedChats, previewDataset, saveDataset, type LabResult } from "./modelLabApi";
import { useLoad } from "./useLoad";

const EMPTY_REVIEW: ReviewState = { removed: [], included: [] };

/**
 * Training datasets: a JSONL file and/or saved chats, previewed example by example, then saved under a name. Nothing from a
 * chat is used unless it is picked, and a change to the input clears the preview so the review always matches the input.
 */
export function DatasetsPanel() {
  const [fileName, setFileName] = useState<string | null>(null);
  const [fileText, setFileText] = useState<string | null>(null);
  const [fileProblem, setFileProblem] = useState<string | null>(null);
  const [picked, setPicked] = useState<string[]>([]);
  const chats = useLoad<SessionSummary[], null>(null, () => listSavedChats());

  const [preview, setPreview] = useState<DatasetPreview | null>(null);
  const [previewing, setPreviewing] = useState(false);
  const [previewError, setPreviewError] = useState<string | null>(null);
  const [review, setReview] = useState<ReviewState>(EMPTY_REVIEW);
  const [pageNumber, setPageNumber] = useState(1);

  const [name, setName] = useState("");
  const [saving, setSaving] = useState(false);
  const [saveError, setSaveError] = useState<string | null>(null);
  const [saved, setSaved] = useState<string | null>(null);
  const datasets = useLoad<ModelLabDataset[], null>(null, () => listDatasets());

  /** Any change to the input drops the preview, so a save never uses a review of other input. */
  const inputChanged = () => {
    setPreview(null);
    setReview(EMPTY_REVIEW);
    setPageNumber(1);
    setPreviewError(null);
    setSaved(null);
  };

  const chooseFile = async (event: ChangeEvent<HTMLInputElement>) => {
    const file = event.target.files?.[0];
    event.target.value = "";
    if (!file) return;
    inputChanged();
    if (file.size > MAX_FILE_BYTES) {
      setFileName(null);
      setFileText(null);
      setFileProblem("The file is larger than 20 MB. Split it into smaller files.");
      return;
    }
    setFileProblem(null);
    setFileName(file.name);
    setFileText(await file.text());
  };

  const clearFile = () => {
    inputChanged();
    setFileName(null);
    setFileText(null);
    setFileProblem(null);
  };

  const togglePick = (id: string, on: boolean) => {
    inputChanged();
    setPicked((current) => toggleChat(current, id, on));
  };

  const runPreview = async () => {
    setPreviewing(true);
    setPreviewError(null);
    setSaved(null);
    const result = await previewDataset({ jsonl: fileText, chatIds: picked });
    setPreviewing(false);
    if (!result.ok) {
      setPreview(null);
      setPreviewError(result.message);
      return;
    }
    setPreview(result.data);
    setReview(EMPTY_REVIEW);
    setPageNumber(1);
  };

  const examples = preview?.examples ?? [];
  const errors = preview?.errors ?? [];
  const kept = preview ? keptCount(examples, review) : 0;
  const flaggedCount = examples.filter(isFlagged).length;
  const view = pageOf(examples, pageNumber);
  const warning = preview ? smallSetWarning(kept) : null;
  const trimmedName = name.trim();
  const nameIssue = trimmedName === "" ? null : nameProblem(name);
  const saveEnabled = canSave({ hasPreview: preview !== null, errorCount: errors.length, kept, name, saving });

  const removeExample = (index: number) => setReview((current) => ({ ...current, removed: [...current.removed, index] }));
  const putBack = (index: number) => setReview((current) => ({ ...current, removed: current.removed.filter((entry) => entry !== index) }));
  const includeFlagged = (index: number) => setReview((current) => ({ ...current, included: [...current.included, index] }));
  const leaveOut = (index: number) => setReview((current) => ({ ...current, included: current.included.filter((entry) => entry !== index) }));

  const save = async () => {
    if (!preview) return;
    setSaving(true);
    setSaveError(null);
    setSaved(null);
    const result: LabResult<ModelLabDataset> = await saveDataset(buildSaveRequest({ name, jsonl: fileText, chatIds: picked, review }));
    setSaving(false);
    if (!result.ok) {
      setSaveError(result.message);
      return;
    }
    setSaved(`Saved ${result.data.name} with ${result.data.examples} example${result.data.examples === 1 ? "" : "s"}.`);
    setName("");
    setPreview(null);
    setReview(EMPTY_REVIEW);
    datasets.retry();
  };

  return (
    <div className="ml-datasets">
      <section className="ml-make" aria-labelledby="ml-data-build-title">
        <h2 id="ml-data-build-title" className="ml-h2">
          Build a dataset
        </h2>
        <p className="ml-note">
          A dataset is a list of example chats for training: one example per line of a .jsonl file, each with its messages. Choose a file, pick saved chats,
          or both, then preview.
        </p>
        <p className="ml-notice ml-notice-plain">{CHAT_SOURCE_NOTE}</p>

        <div className="ml-field">
          <label className="ml-label" htmlFor="ml-dataset-file">
            JSONL file
          </label>
          <input id="ml-dataset-file" className="ml-file" type="file" accept=".jsonl" onChange={chooseFile} />
          <p className="ml-setting-message">
            {fileProblem ? <span className="ml-setting-error">{fileProblem}</span> : fileName ? `Using ${fileName}.` : "Each line: {\"messages\":[{\"role\":\"user\",...},{\"role\":\"assistant\",...}]}"}
          </p>
          {fileName && (
            <Button size="sm" variant="ghost" onClick={clearFile}>
              Remove file
            </Button>
          )}
        </div>

        <fieldset className="ml-chat-picker">
          <legend className="ml-label">Saved chats</legend>
          {chats.load.status === "loading" && <p className="ml-note">Loading chats...</p>}
          {chats.load.status === "error" && (
            <div className="ml-notice ml-notice-error" role="alert">
              <p>Could not load the chats. {chats.load.message}</p>
              <Button size="sm" onClick={chats.retry}>
                Try again
              </Button>
            </div>
          )}
          {chats.load.status === "ready" && chats.load.data.length === 0 && <p className="ml-note">No saved chats yet.</p>}
          {chats.load.status === "ready" && chats.load.data.length > 0 && (
            <ul className="ml-chat-list" aria-label="Saved chats to use">
              {chats.load.data.map((chat) => (
                <li key={chat.id}>
                  <label className="ml-task">
                    <input type="checkbox" checked={picked.includes(chat.id)} onChange={(event) => togglePick(chat.id, event.target.checked)} />
                    <span className="ml-chat-title">{chat.title || "Untitled"}</span>
                    <span className="ml-note">
                      {chat.messageCount} message{chat.messageCount === 1 ? "" : "s"} · {new Date(chat.updatedAtUtc).toLocaleDateString()}
                    </span>
                  </label>
                </li>
              ))}
            </ul>
          )}
        </fieldset>

        <div className="ml-actions">
          <Button variant="primary" disabled={!canPreview(fileText, picked) || previewing} onClick={runPreview}>
            {previewing ? "Previewing..." : "Preview"}
          </Button>
          {!canPreview(fileText, picked) && !previewing && <span className="ml-note">Choose a file or pick a chat first.</span>}
        </div>
        {previewError && (
          <p className="ml-notice ml-notice-error" role="alert">
            {previewError}
          </p>
        )}
      </section>

      {preview && (
        <section className="ml-review" aria-labelledby="ml-data-review-title">
          <h2 id="ml-data-review-title" className="ml-h2">
            Review
          </h2>
          <p className="ml-counts" aria-live="polite">
            {examples.length} example{examples.length === 1 ? "" : "s"}: {kept} will be saved, {flaggedCount} flagged, {review.removed.length} removed.
          </p>

          {errors.length > 0 && (
            <div className="ml-notice ml-notice-error" role="alert">
              <p>
                {errors.length} problem{errors.length === 1 ? "" : "s"} in the input. Nothing can be saved until they are fixed.
              </p>
              <ul className="ml-error-list">
                {errors.map((problem, index) => (
                  <li key={index}>{problem.line === null ? problem.message : `Line ${problem.line}: ${problem.message}`}</li>
                ))}
              </ul>
            </div>
          )}

          {examples.length === 0 ? (
            <p className="ml-note">No examples came out of this input.</p>
          ) : (
            <>
              <ul className="ml-example-list" aria-label="Examples">
                {view.items.map((example) => (
                  <ExampleCard
                    key={example.index}
                    example={example}
                    kept={isKept(example, review)}
                    removed={review.removed.includes(example.index)}
                    included={review.included.includes(example.index)}
                    onRemove={() => removeExample(example.index)}
                    onPutBack={() => putBack(example.index)}
                    onInclude={() => includeFlagged(example.index)}
                    onLeaveOut={() => leaveOut(example.index)}
                  />
                ))}
              </ul>
              {view.pages > 1 && (
                <nav className="ml-pager" aria-label="Example pages">
                  <Button size="sm" variant="ghost" disabled={view.page <= 1} onClick={() => setPageNumber(view.page - 1)}>
                    Previous
                  </Button>
                  <span className="ml-note">
                    Page {view.page} of {view.pages}
                  </span>
                  <Button size="sm" variant="ghost" disabled={view.page >= view.pages} onClick={() => setPageNumber(view.page + 1)}>
                    Next
                  </Button>
                </nav>
              )}
            </>
          )}
        </section>
      )}

      {preview && (
        <section className="ml-save" aria-labelledby="ml-data-save-title">
          <h2 id="ml-data-save-title" className="ml-h2">
            Save
          </h2>
          {warning && (
            <p className="ml-notice ml-notice-warn" role="note">
              {warning}
            </p>
          )}
          <div className="ml-field">
            <label className="ml-label" htmlFor="ml-dataset-name">
              Dataset name
            </label>
            <input
              id="ml-dataset-name"
              className="ui-input"
              value={name}
              maxLength={120}
              aria-invalid={nameIssue !== null || undefined}
              aria-describedby="ml-dataset-name-help"
              onChange={(event) => setName(event.target.value)}
            />
            <p id="ml-dataset-name-help" className={cx("ml-setting-message", nameIssue && "ml-setting-error")}>
              {nameIssue ?? "1 to 60 characters."}
            </p>
          </div>
          <div className="ml-actions">
            <Button variant="primary" disabled={!saveEnabled} onClick={save}>
              {saving ? "Saving..." : `Save ${kept} example${kept === 1 ? "" : "s"}`}
            </Button>
            <span className="ml-note">{SAVE_NOTE}</span>
          </div>
          {saveError && (
            <p className="ml-notice ml-notice-error" role="alert">
              {saveError}
            </p>
          )}
        </section>
      )}

      {saved && (
        <p className="ml-notice ml-notice-ok" role="status">
          {saved}
        </p>
      )}

      <section className="ml-list" aria-labelledby="ml-data-list-title">
        <h2 id="ml-data-list-title" className="ml-h2">
          Saved datasets
        </h2>
        <DatasetList load={datasets.load} onRetry={datasets.retry} onDeleted={datasets.retry} />
      </section>
    </div>
  );
}

/** One example in the review: its messages, its source, its flag, and the buttons that remove it or decide a flagged one. */
function ExampleCard({
  example,
  kept,
  removed,
  included,
  onRemove,
  onPutBack,
  onInclude,
  onLeaveOut,
}: {
  example: DatasetExample;
  kept: boolean;
  removed: boolean;
  included: boolean;
  onRemove: () => void;
  onPutBack: () => void;
  onInclude: () => void;
  onLeaveOut: () => void;
}) {
  const flagged = isFlagged(example);
  return (
    <li className={cx("ml-example", !kept && "ml-example-out")}>
      <div className="ml-example-head">
        <span className="ml-example-title">Example {example.index + 1}</span>
        <span className="ml-note">{sourceText(example)}</span>
        {flagged && <Pill tone="red">Possible secret</Pill>}
        {removed && <Pill>Removed</Pill>}
        {flagged && !removed && included && <Pill tone="amber">Included</Pill>}
      </div>
      {flagged && <p className="ml-setting-message ml-setting-error">{FLAG_NOTE}</p>}
      <ol className="ml-messages">
        {example.messages.map((message, position) => (
          <li key={position} className="ml-message">
            <span className="ml-role">{message.role}</span>
            <pre className="ml-message-text">{message.content}</pre>
          </li>
        ))}
      </ol>
      <div className="ml-actions">
        {flagged && !removed &&
          (included ? (
            <Button size="sm" variant="ghost" onClick={onLeaveOut}>
              Leave out
            </Button>
          ) : (
            <Button size="sm" onClick={onInclude}>
              Include anyway
            </Button>
          ))}
        {removed ? (
          <Button size="sm" variant="ghost" onClick={onPutBack}>
            Put back
          </Button>
        ) : (
          <Button size="sm" variant="ghost" icon="trash" onClick={onRemove}>
            Remove
          </Button>
        )}
      </div>
    </li>
  );
}

/** The saved datasets, each with its size and a delete with a confirm step. */
function DatasetList({ load, onRetry, onDeleted }: { load: ReturnType<typeof useLoad<ModelLabDataset[], null>>["load"]; onRetry: () => void; onDeleted: () => void }) {
  const [confirming, setConfirming] = useState<string | null>(null);
  const [deleting, setDeleting] = useState<string | null>(null);
  const [deleteError, setDeleteError] = useState<string | null>(null);
  const [removedIds, setRemovedIds] = useState<string[]>([]);

  if (load.status === "loading") return <p className="ml-note">Loading datasets...</p>;
  if (load.status === "error") {
    return (
      <div className="ml-notice ml-notice-error" role="alert">
        <p>Could not load the datasets. {load.message}</p>
        <Button size="sm" onClick={onRetry}>
          Try again
        </Button>
      </div>
    );
  }

  const datasets = load.data.filter((dataset) => !removedIds.includes(dataset.id));
  if (datasets.length === 0) return <p className="ml-note">No saved datasets yet.</p>;

  const remove = async (dataset: ModelLabDataset) => {
    setDeleting(dataset.id);
    setDeleteError(null);
    const result = await deleteDataset(dataset.id);
    setDeleting(null);
    setConfirming(null);
    if (result.ok) {
      setRemovedIds((ids) => [...ids, dataset.id]);
      onDeleted();
    } else {
      setDeleteError(`Could not delete ${dataset.name}. ${result.message}`);
    }
  };

  return (
    <div className="ml-variants">
      {deleteError && (
        <p className="ml-notice ml-notice-error" role="alert">
          {deleteError}
        </p>
      )}
      <ul className="ml-variant-list" aria-label="Datasets">
        {datasets.map((dataset) => (
          <li key={dataset.id} className="ml-variant">
            <div className="ml-variant-head">
              <span className="ml-variant-name">{dataset.name}</span>
              <Pill>{dataset.examples} example{dataset.examples === 1 ? "" : "s"}</Pill>
            </div>
            <p className="ml-variant-from">Saved {new Date(dataset.createdUtc).toLocaleDateString()}</p>
            {confirming === dataset.id ? (
              <div className="ml-confirm" role="group" aria-label={`Confirm delete of ${dataset.name}`}>
                <p>Delete the dataset {dataset.name}? Its file is removed from the lab.</p>
                <div className="ml-actions">
                  <Button size="sm" variant="danger" disabled={deleting === dataset.id} onClick={() => remove(dataset)}>
                    {deleting === dataset.id ? "Deleting..." : "Delete"}
                  </Button>
                  <Button size="sm" variant="ghost" disabled={deleting === dataset.id} onClick={() => setConfirming(null)}>
                    Cancel
                  </Button>
                </div>
              </div>
            ) : (
              <div className="ml-actions">
                <Button size="sm" variant="ghost" icon="trash" aria-label={`Delete ${dataset.name}`} onClick={() => setConfirming(dataset.id)}>
                  Delete
                </Button>
              </div>
            )}
          </li>
        ))}
      </ul>
    </div>
  );
}
