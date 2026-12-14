"use client";

import { useState } from "react";
import { ButtonLink } from "../ui/Button";
import { cx } from "../ui/cx";
import { ThemeSwitch } from "../theme/ThemeSwitch";
import { ComparePanel } from "./ComparePanel";
import type { ComparePreset } from "./compareModel";
import { DatasetsPanel } from "./DatasetsPanel";
import { TrainingPanel } from "./TrainingPanel";
import { VariantsPanel } from "./VariantsPanel";

/**
 * The sections of the model lab. A new one is added here with its own panel and no change to the page
 * around them.
 */
const SECTIONS = [
  { id: "variants", label: "Variants" },
  { id: "compare", label: "Compare" },
  { id: "datasets", label: "Datasets" },
  { id: "training", label: "Training" },
] as const;
type SectionId = (typeof SECTIONS)[number]["id"];

/** The model lab page: a header with a way back to the chat, the section tabs, and the open section. */
export function ModelLabView() {
  const [section, setSection] = useState<SectionId>("variants");
  // A preset is set by another tab (a finished training job); it applies to the Compare tab until the user picks a tab.
  const [comparePreset, setComparePreset] = useState<ComparePreset | null>(null);
  const openSection = (id: SectionId) => {
    setComparePreset(null);
    setSection(id);
  };
  const compareWith = (preset: ComparePreset) => {
    setComparePreset(preset);
    setSection("compare");
  };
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
                  onClick={() => openSection(entry.id)}
                >
                  {entry.label}
                </button>
              </li>
            ))}
          </ul>
        </nav>
        {section === "variants" && <VariantsPanel />}
        {section === "compare" && <ComparePanel preset={comparePreset} />}
        {section === "datasets" && <DatasetsPanel />}
        {section === "training" && <TrainingPanel onCompare={compareWith} />}
      </main>
    </div>
  );
}
