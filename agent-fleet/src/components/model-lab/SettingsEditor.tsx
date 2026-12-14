"use client";

import { Pill } from "../ui/Badge";
import { cx } from "../ui/cx";
import { planBadge, type SettingRow } from "./modelLabModel";

/**
 * The settings table of an installed model. Each row shows the base value, takes a new one, and says in a badge whether
 * plan runs pick it up. Settings that do not reach plan runs stay editable but look quieter.
 */
export function SettingsEditor({ rows, onInput }: { rows: SettingRow[]; onInput: (name: string, text: string) => void }) {
  return (
    <ul className="ml-settings" aria-label="Settings">
      {rows.map((row) => {
        const { name, kind, note } = row.setting;
        const badge = planBadge(row.setting);
        const multiline = kind === "list" || kind === "text";
        const inputId = `ml-input-${name}`;
        const messageId = `ml-message-${name}`;
        const invalid = row.state.kind === "invalid";
        return (
          <li key={name} className={cx("ml-setting", !row.reachesPlanRuns && "ml-setting-quiet", row.state.kind === "changed" && "ml-setting-changed")}>
            <div className="ml-setting-head">
              <code className="ml-setting-name">{name}</code>
              <Pill tone={badge.tone}>{row.badge}</Pill>
            </div>
            <p className="ml-setting-note">{note}</p>
            <div className="ml-setting-values">
              <div className="ml-setting-base">
                <span className="ml-label">Base value</span>
                <span className="ml-base-value">{row.base}</span>
              </div>
              <div className="ml-setting-new">
                <label className="ml-label" htmlFor={inputId}>
                  New value
                </label>
                {multiline ? (
                  <textarea
                    id={inputId}
                    className="ui-input ml-textarea"
                    rows={kind === "list" ? 3 : 2}
                    value={row.input}
                    placeholder={kind === "list" ? "One entry per line" : "Leave empty to keep the base value"}
                    aria-invalid={invalid || undefined}
                    aria-describedby={messageId}
                    onChange={(event) => onInput(name, event.target.value)}
                  />
                ) : (
                  <input
                    id={inputId}
                    className="ui-input"
                    inputMode="decimal"
                    value={row.input}
                    placeholder="Leave empty to keep the base value"
                    aria-invalid={invalid || undefined}
                    aria-describedby={messageId}
                    onChange={(event) => onInput(name, event.target.value)}
                  />
                )}
                <p id={messageId} className={cx("ml-setting-message", invalid && "ml-setting-error")}>
                  {row.state.kind === "changed" && "Will be sent with the variant."}
                  {row.state.kind === "same" && "Same as the base value, so it is not sent."}
                  {row.state.kind === "invalid" && row.state.problem}
                  {row.state.kind === "empty" && "No change."}
                </p>
              </div>
            </div>
          </li>
        );
      })}
    </ul>
  );
}
