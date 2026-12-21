"use client";

import { useState, type ReactNode } from "react";
import type { ModelLabStatus } from "@/wire/modelLab";
import { ButtonLink } from "../ui/Button";
import { cx } from "../ui/cx";
import { ThemeSwitch } from "../theme/ThemeSwitch";
import { shareEqual } from "../shared/shareEqual";
import { useChainedPolling } from "../shared/usePolling";
import { ComparePanel } from "./ComparePanel";
import type { ComparePreset } from "./compareModel";
import { DatasetsPanel } from "./DatasetsPanel";
import { labBusyReason } from "./modelLabModel";
import { readLabStatus } from "./modelLabApi";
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

/** How often the lab's busy state is read again while the page is visible. */
const STATUS_POLL_MS = 5000;

/**
 * The model lab page: a header with a way back to the chat, a banner while the lab is busy, the section tabs, and the
 * sections. Every section stays mounted; the ones not open are hidden, so their forms and running polls survive a tab switch.
 */
export function ModelLabView() {
  const [section, setSection] = useState<SectionId>("variants");
  const [status, setStatus] = useState<ModelLabStatus | null>(null);
  // Read while the page is visible. An older backend without the status route answers with a failure, so nothing shows.
  useChainedPolling(
    async () => {
      const result = await readLabStatus();
      // An answer equal to the one held keeps it, so the page and its four sections are not redrawn every five seconds.
      setStatus((held) => shareEqual(held, result.ok ? result.data : null));
      return STATUS_POLL_MS;
    },
    [],
    { pauseWhenHidden: true },
  );
  const busyReason = labBusyReason(status);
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
        {busyReason !== null && (
          <p className="ml-notice ml-notice-warn" role="note">
            The lab is busy: {busyReason}
          </p>
        )}
        <nav aria-label="Model lab sections" className="ml-tabs">
          <ul>
            {SECTIONS.map((entry) => (
              <li key={entry.id}>
                <button
                  type="button"
                  className={cx("ml-tab", section === entry.id && "ml-tab-active")}
                  aria-current={section === entry.id ? "page" : undefined}
                  aria-controls={sectionId(entry.id)}
                  onClick={() => openSection(entry.id)}
                >
                  {entry.label}
                </button>
              </li>
            ))}
          </ul>
        </nav>
        <SectionPanel id="variants" open={section === "variants"}>
          <VariantsPanel />
        </SectionPanel>
        <SectionPanel id="compare" open={section === "compare"}>
          <ComparePanel preset={comparePreset} busyReason={busyReason} />
        </SectionPanel>
        <SectionPanel id="datasets" open={section === "datasets"}>
          <DatasetsPanel />
        </SectionPanel>
        <SectionPanel id="training" open={section === "training"}>
          <TrainingPanel onCompare={compareWith} busyReason={busyReason} />
        </SectionPanel>
      </main>
    </div>
  );
}

function sectionId(id: SectionId): string {
  return `ml-section-${id}`;
}

/** One section. It is hidden, not unmounted, while another section is open. */
function SectionPanel({ id, open, children }: { id: SectionId; open: boolean; children: ReactNode }) {
  return (
    <div id={sectionId(id)} hidden={!open}>
      {children}
    </div>
  );
}
