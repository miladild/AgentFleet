"use client";

import { useState } from "react";
import { ButtonLink } from "../ui/Button";
import { cx } from "../ui/cx";
import { ThemeSwitch } from "../theme/ThemeSwitch";
import { ComparePanel } from "./ComparePanel";
import { DatasetsPanel } from "./DatasetsPanel";
import { VariantsPanel } from "./VariantsPanel";

/**
 * The sections of the model lab. The later ones (Training) are added here with their own panel and no change to the page
 * around them.
 */
const SECTIONS = [
  { id: "variants", label: "Variants" },
  { id: "compare", label: "Compare" },
  { id: "datasets", label: "Datasets" },
] as const;
type SectionId = (typeof SECTIONS)[number]["id"];

/** The model lab page: a header with a way back to the chat, the section tabs, and the open section. */
export function ModelLabView() {
  const [section, setSection] = useState<SectionId>("variants");
  return (
    <div className="ml-page">
      <header className="ml-bar">
        <ButtonLink href="/" size="sm" variant="ghost" className="ml-back">
          Back to chat
        </ButtonLink>
        <span className="flex-1" />
        <ThemeSwitch />
      </header>
      <main className="ml-main">
        <div className="ml-heading">
          <h1 className="ml-title">Model lab</h1>
          <p className="ml-subtitle">Make variants of the models on your machines and see which settings reach plan runs.</p>
        </div>
        <nav aria-label="Model lab sections" className="ml-tabs">
          <ul>
            {SECTIONS.map((entry) => (
              <li key={entry.id}>
                <button
                  type="button"
                  className={cx("ml-tab", section === entry.id && "ml-tab-active")}
                  aria-current={section === entry.id ? "page" : undefined}
                  onClick={() => setSection(entry.id)}
                >
                  {entry.label}
                </button>
              </li>
            ))}
          </ul>
        </nav>
        {section === "variants" && <VariantsPanel />}
        {section === "compare" && <ComparePanel />}
        {section === "datasets" && <DatasetsPanel />}
      </main>
    </div>
  );
}
