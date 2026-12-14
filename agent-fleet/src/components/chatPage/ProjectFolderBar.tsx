"use client";

import { useEffect, useId, useState } from "react";
import { setProjectFolder, useProjectFolder } from "./projectFolder";
import { sendJson } from "../shared/apiClient";
import { Button, Icon, cx } from "../ui";

/**
 * "Project folder": the folder the user works in. Every message then carries that folder as context, so "run the tests"
 * or "where is login handled?" work without typing the path. The assistant can also set it when you name a project in chat.
 */
export function ProjectFolderBar({ className }: { className?: string }) {
  const folder = useProjectFolder();
  const inputId = useId();
  const [editing, setEditing] = useState(false);
  const [value, setValue] = useState("");
  const [note, setNote] = useState<{ text: string; bad: boolean } | null>(null);

  // Say what the folder looks like, from the project overview tool (the path is on the hub, not in this browser).
  useEffect(() => {
    if (!folder) {
      setNote(null);
      return;
    }
    let cancelled = false;
    sendJson("/api/tools/run", "POST", { name: "project_overview", arguments: { path: folder, depth: 1 } })
      .then((res) => (res.ok ? res.json() : null))
      .then((data: { ok: boolean; output: string } | null) => {
        if (cancelled || !data) return;
        if (!data.ok) return setNote({ text: data.output.replace(/^Error:\s*/, ""), bad: true });
        const hints = data.output.split("How to build and test, from the project files:")[1]?.trim().split("\n") ?? [];
        const first = hints.find((line) => line.startsWith("- ") && !line.includes("nothing recognised"));
        setNote({ text: first ? first.slice(2) : "Found on the hub.", bad: false });
      })
      .catch(() => {});
    return () => {
      cancelled = true;
    };
  }, [folder]);

  function save() {
    setProjectFolder(value);
    setEditing(false);
  }

  if (editing || !folder) {
    return (
      <div className={cx("proj", className)}>
        <label className="proj-heading" htmlFor={inputId}>
          Project folder
        </label>
        <div className="proj-edit">
          <input
            id={inputId}
            className="ui-input"
            value={editing ? value : ""}
            onFocus={() => {
              if (!editing) {
                setValue(folder);
                setEditing(true);
              }
            }}
            onChange={(e) => {
              setValue(e.target.value);
              setEditing(true);
            }}
            onKeyDown={(e) => {
              if (e.key === "Enter") save();
              if (e.key === "Escape") {
                // Only the edit ends here: a drawer the folder sits in stays open.
                e.preventDefault();
                setEditing(false);
              }
            }}
            placeholder="C:\projects\my-app (optional)"
            spellCheck={false}
          />
          {editing && (
            <Button size="sm" onClick={save}>
              {value.trim() ? "Use it" : "Clear"}
            </Button>
          )}
        </div>
        <p className="proj-note">Optional. Then you can just say &quot;run the tests&quot;.</p>
      </div>
    );
  }

  return (
    <div className={cx("proj", className)}>
      <h2 className="proj-heading">Project folder</h2>
      <div className="proj-row">
        <Icon name="folder" size={14} />
        <span className="proj-path" title={folder}>
          {folder}
        </span>
        <button
          type="button"
          className="ui-link"
          onClick={() => {
            setValue(folder);
            setEditing(true);
          }}
        >
          Change
        </button>
        <Button variant="ghost" size="sm" iconOnly icon="close" aria-label="Forget the folder" title="Forget the folder" onClick={() => setProjectFolder("")} />
      </div>
      {note && (
        <p className={cx("proj-note", note.bad && "proj-note-bad")} title={note.text}>
          {note.text}
        </p>
      )}
    </div>
  );
}
