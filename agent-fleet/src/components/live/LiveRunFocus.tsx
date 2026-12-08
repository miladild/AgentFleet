import type { ComponentProps } from "react";
import { PlanBanner } from "./LiveBanners";
import { Pipeline } from "./PipelineGraph";
import type { LivePlan } from "./useLiveFeed";
import type { useMachineColors } from "./liveHelpers";
import type { useNewer } from "./liveCurrent";
import type { stagesOf } from "./pipelineLayout";
import type { useLiveFeed } from "./useLiveFeed";
import { statusWords } from "@/components/shared/textFormat";
import type { Why } from "./why";

type PipelineProps = ComponentProps<typeof Pipeline>;
type Newer = NonNullable<ReturnType<typeof useNewer>>;

/** The pipeline of a plan run, with the banner that points to a newer plan in the same conversation. */
export function LiveRunFocus({
  plan,
  steps,
  stages,
  activity,
  colorOf,
  failures,
  selected,
  connected,
  newer,
  reducedMotion,
  onInspect,
  onSelect,
  onHover,
}: {
  plan: LivePlan;
  steps: LivePlan["steps"];
  stages: ReturnType<typeof stagesOf>;
  activity: ReturnType<typeof useLiveFeed>["activity"];
  colorOf: ReturnType<typeof useMachineColors>;
  failures: Map<number, Why>;
  selected: number | null;
  connected: boolean;
  newer: Newer | null;
  reducedMotion: boolean;
  onInspect: (id: number) => void;
  onSelect: PipelineProps["onSelect"];
  onHover: PipelineProps["onHover"];
}) {
  return (
    <section className="live-tile focus">
      <header>
        <b>pipeline</b> {stages.length} stages · {steps.length} steps
        <span className="spacer" />
        {!connected && <span role="status" style={{ color: "var(--red)" }}>reconnecting…</span>}
        {plan.workingDirectory && (
          <span className="path" title={plan.workingDirectory}>
            {plan.workingDirectory}
          </span>
        )}
      </header>
      {newer && newer.kind !== "none" && <NewerBanner newer={newer} />}
      <PlanBanner plan={plan} onInspect={onInspect} />
      <Pipeline
        steps={steps}
        stages={stages}
        activity={activity}
        colorOf={colorOf}
        failures={failures}
        selected={selected}
        onSelect={onSelect}
        onHover={onHover}
        reducedMotion={reducedMotion}
      />
    </section>
  );
}

function NewerBanner({ newer }: { newer: Exclude<Newer, { kind: "none" }> }) {
  return (
    <a className="live-banner info compact" href={newer.kind === "planning" ? `/live?context=${newer.contextId}` : `/live/${newer.planId}`}>
      <span className="icon">◉</span>
      {newer.kind === "planning" ? (
        <span>a new plan is being worked out in this conversation</span>
      ) : (
        <span>
          newer in this conversation: <b>{newer.title}</b> ({statusWords(newer.status)})
        </span>
      )}
      <span className="go">watch ▸</span>
    </a>
  );
}
