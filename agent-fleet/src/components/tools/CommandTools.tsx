"use client";

import { useState } from "react";
import { CommandToolCard } from "./CommandToolCard";
import { CommandToolForm } from "./CommandToolForm";
import { type CommandToolConfig, type CommandToolStatus } from "./commandToolModel";
import { useCommandToolForm } from "./useCommandToolForm";

/**
 * Tools made from a command, in the Tools tab. The command runs as a program with separate arguments, never through a
 * shell, so what the model fills in is always one argument.
 */
export function CommandTools({
  tools,
  statuses,
  saving,
  onSave,
}: {
  tools: Record<string, CommandToolConfig>;
  statuses: CommandToolStatus[];
  saving: boolean;
  onSave: (tools: Record<string, CommandToolConfig>) => Promise<boolean>;
}) {
  const [trying, setTrying] = useState<string | null>(null);
  const editor = useCommandToolForm(tools, onSave);
  const { form, setForm, testValues, setTestValues, test, problem, busy, used } = editor;

  return (
    <div className="space-y-2">
      <div className="flex items-baseline justify-between">
        <h3 className="text-xs uppercase tracking-wide text-neutral-500">Your own tools</h3>
        {!form && (
          <button type="button" onClick={editor.startNew} className="text-[11px] text-sky-400 hover:underline">
            + New tool from a command
          </button>
        )}
      </div>
      <p className="text-xs text-neutral-500">
        Turn a command you run often into a tool: <code>dotnet test {"{project}"}</code> becomes a tool the model calls with a
        project. It runs as a program, not through a shell, so a value the model fills in is always one argument.
      </p>

      {Object.keys(tools).length === 0 && !form && <p className="text-xs text-neutral-600">None yet.</p>}
      {Object.entries(tools).map(([name, tool]) => (
        <CommandToolCard
          key={name}
          name={name}
          tool={tool}
          status={statuses.find((s) => s.name === name)}
          tools={tools}
          saving={saving}
          onSave={onSave}
          trying={trying}
          setTrying={setTrying}
          onEdit={editor.startEdit}
        />
      ))}

      {form && (
        <CommandToolForm
          form={form}
          setForm={setForm}
          testValues={testValues}
          setTestValues={setTestValues}
          used={used}
          busy={busy}
          saving={saving}
          problem={problem}
          test={test}
          onStartFrom={editor.startFrom}
          onCancel={editor.closeForm}
          runTest={editor.runTest}
          save={editor.save}
        />
      )}
    </div>
  );
}
