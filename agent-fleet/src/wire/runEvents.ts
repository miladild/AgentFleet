// One entry of a plan's run log, as the backend writes it (Planning/Domain/PlanRunEvent.cs).

/** One entry of a plan's run log: what happened, when, and the details the run recorded for it. */
export type PlanRunEvent = {
  atUtc: string;
  stepId: number | null;
  attempt: number | null;
  kind: string;
  tier: string | null;
  node: string | null;
  modelNode?: string | null;
  model?: string | null;
  contextCeiling?: number | null;
  loopGuardNotes?: number | null;
  /** On a classified round: how many failing tests passed before the step. */
  brokenTests?: number | null;
  workspaceNode?: string | null;
  failureClass?: string | null;
  failureSignature?: string | null;
  failureSignatureSize?: number | null;
  filesChanged?: number | null;
  toolCalls?: number | null;
  editToolCalled?: boolean | null;
  /** The repair ladder: 1 the requested tier, 2 the hub model in the same conversation, 3 a fresh conversation. */
  rung?: number | null;
  /** The round within that rung: the model works, then the approved check runs. */
  round?: number | null;
  changedFiles?: string[] | null;
  /** On a round-classified event: the working time of the round, its model call and its check. */
  durationSeconds?: number | null;
  /** On a check event: the outcome class of the check's run, by name, such as time-limit; null in older logs. */
  outcomeClass?: string | null;
  /** On a check event: how long the check ran, in seconds; null in older logs. */
  seconds?: number | null;
  /** On a check-healed event: the check as it was, and the check the step has from now on. */
  checkBefore?: string | null;
  checkAfter?: string | null;
  detail: string;
};
