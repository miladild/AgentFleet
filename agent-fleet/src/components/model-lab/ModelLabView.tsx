"use client";

import { useState, type ReactNode } from "react";
import type { ModelLabStatus } from "@/wire/modelLab";
import { Button, ButtonLink } from "../ui/Button";
import { cx } from "../ui/cx";
import { ThemeSwitch } from "../theme/ThemeSwitch";
import { shareEqual } from "../shared/shareEqual";
import { useChainedPolling } from "../shared/usePolling";
import { ComparePanel } from "./ComparePanel";
import type { ComparePreset } from "./compareModel";
import { DatasetsPanel } from "./DatasetsPanel";
import { LabMake, type ReuseRequest } from "./LabMake";
import { LabRuns } from "./LabRuns";
import { labBusyReason } from "./modelLabModel";
import { readLabStatus } from "./modelLabApi";
import type { ActiveRun } from "./recipe";
import { VariantsPanel } from "./VariantsPanel";

/**
 * The sections of the model lab, in the order a model is made: teach it, look at the run, compare it. A new one is added here
 * with its own panel and no change to the page around them.
 */
const SECTIONS = [
  { id: "make", label: "Make a model" },
  { id: "examples", label: "Examples" },
  { id: "results", label: "Results" },
  { id: "compare", label: "Compare" },
  { id: "answers", label: "Answer settings" },
] as const;
type SectionId = (typeof SECTIONS)[number]["id"];

/** How often the lab's busy state is read again while the page is visible. */
const STATUS_POLL_MS = 5000;

/**
 * The model lab page: a header with a way back to the chat, a banner while the lab is busy, the section tabs, and the
 * sections. Every section stays mounted; the ones not open are hidden, so their forms and running polls survive a tab switch.
 */
export function ModelLabView() {
  const [section, setSection] = useState<SectionId>("make");
  const [status, setStatus] = useState<ModelLabStatus | null>(null);
  // Read while the page is visible. An older backend without the status route answers with a failure, so nothing shows.
  useChainedPolling(
    async () => {
      const result = await readLabStatus();
      // An answer equal to the one held keeps it, so the page and its sections are not redrawn every five seconds.
      setStatus((held) => shareEqual(held, result.ok ? result.data : null));
      return STATUS_POLL_MS;
    },
    [],
    { pauseWhenHidden: true },
  );
  const busyReason = labBusyReason(status);
  // A preset is set by another section (a finished run); it applies to Compare until the user picks a section.
  const [comparePreset, setComparePreset] = useState<ComparePreset | null>(null);
  const [startedId, setStartedId] = useState<string | null>(null);
  const [active, setActive] = useState<ActiveRun | null>(null);
  const [reuse, setReuse] = useState<ReuseRequest | null>(null);
  // Whether the examples were opened from the recipe, so that the way back is offered there.
  const [addingExamples, setAddingExamples] = useState(false);

  const openSection = (id: SectionId) => {
    setComparePreset(null);
    setAddingExamples(false);
    setSection(id);
  };
  /** Opens a section from a button inside another one. That button is hidden with its section, so the focus goes along. */
  const goTo = (id: SectionId) => {
    openSection(id);
    requestAnimationFrame(() => document.getElementById(sectionId(id))?.focus());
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
      <main className="ml-main lb-main">
        <div className="ml-heading">
          <h1 className="ml-title">Model lab</h1>
          <p className="ml-subtitle">Teach a model with your own examples, and see whether it got better.</p>
        </div>
        {busyReason !== null && (
          <p className="ml-notice ml-notice-warn lb-banner" role="note">
            The lab is busy: {busyReason}
          </p>
        )}
        <nav aria-label="Model lab sections" className="ml-tabs">
          <ul>
            {SECTIONS.map((entry) => (
              <li key={entry.id}>
                <button
                  type="button"
                  className={cx("ml-tab lb-tab", section === entry.id && "ml-tab-active")}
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
        <SectionPanel id="make" open={section === "make"} wide>
          <LabMake
            open={section === "make"}
            busyReason={busyReason}
            active={active}
            reuse={reuse}
            onOpenDatasets={() => {
              goTo("examples");
              setAddingExamples(true);
            }}
            onStarted={(job) => {
              setStartedId(job.id);
              goTo("results");
            }}
            onShowRun={() => goTo("results")}
          />
        </SectionPanel>
        <SectionPanel id="examples" open={section === "examples"}>
          {addingExamples && (
            <div className="lb-note lb-back">
              <p>Save your examples here. They are picked for you when you go back.</p>
              <Button onClick={() => goTo("make")} className="lb-btn">
                Back to your model
              </Button>
            </div>
          )}
          <DatasetsPanel />
        </SectionPanel>
        <SectionPanel id="results" open={section === "results"}>
          <LabRuns
            startedId={startedId}
            onActive={setActive}
            onCompare={(preset) => {
              goTo("compare");
              setComparePreset(preset);
            }}
            onReuse={(patch, from) => {
              setReuse({ patch, from });
              goTo("make");
            }}
          />
        </SectionPanel>
        <SectionPanel id="compare" open={section === "compare"}>
          <ComparePanel preset={comparePreset} busyReason={busyReason} />
        </SectionPanel>
        <SectionPanel id="answers" open={section === "answers"}>
          <p className="lb-lead">
            Make a copy of an installed model that answers differently: calmer, freer, or with fixed instructions. This teaches it nothing and takes a moment.
          </p>
          <VariantsPanel />
        </SectionPanel>
      </main>
    </div>
  );
}

function sectionId(id: SectionId): string {
  return `ml-section-${id}`;
}

/** One section. It is hidden, not unmounted, while another section is open. Only the making part uses the whole width. */
function SectionPanel({ id, open, wide = false, children }: { id: SectionId; open: boolean; wide?: boolean; children: ReactNode }) {
  return (
    <div id={sectionId(id)} hidden={!open} tabIndex={-1} className={cx("lb-section", !wide && "lb-section-narrow")}>
      {children}
    </div>
  );
}
