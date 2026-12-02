/**
 * One measured context size for a machine: how much of the model sat on the graphics card,
 * the speed, and whether the run fitted.
 */
export type FitSizeResult = {
  context: number;
  status: string;
  gpuShare: number | null;
  tokensPerSecond: number | null;
  loadSeconds: number | null;
  detail: string | null;
  completedAtUtc: string;
  reused?: boolean;
};

type FitRecommendation = {
  context: number | null;
  doesNotFullyFit: boolean;
  reason: string;
};

/** The latest fit measurement for one machine and model, with its per-size results and the size the backend recommends. */
export type FitLatestResult = {
  node: string;
  model: string;
  results: FitSizeResult[];
  recommendation: FitRecommendation;
  measuredAtUtc: string;
  stale: boolean;
  staleReason: string | null;
  // The share of the model that had to sit in graphics memory for a size to count as on the card, as the backend
  // judged this result. A backend that does not send it is read with DEFAULT_FULL_CARD_SHARE.
  fullFitShare?: number;
};

type SetupFitSummary = {
  line: string;
  replacesStaticReason: boolean;
};

/** Formats a context length in tokens as whole thousands of 1024 tokens, such as 16K for 16384. */
export function formatFitSize(context: number): string {
  return `${Math.round(context / 1024)}K`;
}

function measuredDate(value: string): string {
  const date = new Date(value);
  return Number.isNaN(date.valueOf())
    ? "date unavailable"
    : new Intl.DateTimeFormat("en-NZ", { day: "numeric", month: "short", timeZone: "UTC" }).format(date);
}

const DEFAULT_FULL_CARD_SHARE = 0.9;

function fullCardShare(result: FitLatestResult): number {
  const share = result.fullFitShare;
  return typeof share === "number" && Number.isFinite(share) && share > 0 && share <= 1 ? share : DEFAULT_FULL_CARD_SHARE;
}

// A size counts as sitting on the card only when this size's own share is high enough; the recommendation's flag looks
// at the smallest size, so a larger size can spill even when that flag is false.
function sizeIsFullyOnCard(point: FitSizeResult | undefined, result: FitLatestResult): boolean {
  return point?.gpuShare == null || point.gpuShare >= fullCardShare(result);
}

/** The one-line fit summary for a machine and model, or a note that no measurement exists or no size can be suggested. */
export function formatFitLine(result: FitLatestResult | null): string {
  if (!result) return "Fit not measured yet.";

  const { recommendation } = result;
  if (recommendation.context === null) {
    if (/processor/i.test(recommendation.reason)) return "Fit runs on the processor, no graphics-card fit to suggest.";
    if (result.results.length < 2) return "Fit too few measurements to suggest a size.";
    return `Fit no size to suggest. ${recommendation.reason}`;
  }

  const size = formatFitSize(recommendation.context);
  const point = result.results.find((item) => item.context === recommendation.context);
  const fit = recommendation.doesNotFullyFit
    ? "does not fully fit on the graphics card"
    : sizeIsFullyOnCard(point, result)
      ? "stays on the graphics card"
      : "runs partly on the processor";
  const share = point?.gpuShare === null || point?.gpuShare === undefined
    ? ""
    : ` (${Math.round(point.gpuShare * 100)}% card share)`;
  const speed = point?.tokensPerSecond == null ? "" : `, about ${Math.round(point.tokensPerSecond)} tokens/s`;
  return `Fit ${size} ${fit}${share}${speed} (measured ${measuredDate(result.measuredAtUtc)}).`;
}

/** The sentence saying why a fit measurement is out of date, or null when the measurement is current. */
export function fitStaleReason(result: FitLatestResult | null): string | null {
  if (!result?.stale) return null;
  const reason = result.staleReason?.toLowerCase() ?? "";
  if (reason.includes("server") || reason.includes("version")) return "The server was updated since this was measured.";
  if (reason.includes("model")) return "The model changed since this was measured.";
  return "This measurement is out of date.";
}

/**
 * The status text for one size row: measured, did not fit, could not measure, still measuring, or not yet measured.
 * The current flag says whether this size is the one being measured right now.
 */
export function fitResultStatus(result: FitSizeResult | undefined, current: boolean): string {
  if (result?.status === "ok") {
    const share = result.gpuShare == null ? "" : `, ${Math.round(result.gpuShare * 100)}% card share`;
    const speed = result.tokensPerSecond == null ? "" : `, ${Math.round(result.tokensPerSecond)} tokens/s`;
    return `✓ Measured${share}${speed}`;
  }
  if (result?.status === "doesNotFit") return `× Did not fit${result.detail ? `: ${result.detail}` : ""}`;
  if (result?.status === "error") return `! Could not measure${result.detail ? `: ${result.detail}` : ""}`;
  if (current) return "◉ Measuring";
  return "· Not measured yet";
}

/**
 * Builds the body that starts a fit measurement.
 * The hub machine is sent as confirmed only after the user answered the confirmation box with Measure now.
 */
export function fitStartBody(nodeName: string, confirmed: boolean): { node: string; confirmHub?: true } {
  return confirmed ? { node: nodeName, confirmHub: true } : { node: nodeName };
}

/** Tells whether a refused fit start asks for confirmation of a machine on this computer, so the view shows the confirmation box instead of an error. */
export function fitStartNeedsConfirmation(refusal: { needsConfirmation?: unknown }): boolean {
  return refusal.needsConfirmation === true;
}

/**
 * The line the setup view shows for a model measured on this computer, or null when the result is for another model or missing.
 * It also says whether that line replaces the static reason text.
 */
export function formatSetupFitSummary(model: string, result: FitLatestResult | null): SetupFitSummary | null {
  if (!result || taggedModel(result.model) !== taggedModel(model)) return null;
  if (result.stale) {
    return {
      line: "Measured on this computer: the last result is out of date; measure again.",
      replacesStaticReason: true,
    };
  }

  const context = result.recommendation.context;
  if (context === null) {
    return {
      line: "Measured on this computer: no graphics-card size could be recommended.",
      replacesStaticReason: true,
    };
  }

  const size = formatFitSize(context);
  if (result.recommendation.doesNotFullyFit) {
    return {
      line: `Measured on this computer: ${size} does not fully fit on the graphics card.`,
      replacesStaticReason: true,
    };
  }

  const point = result.results.find((item) => item.context === context);
  if (!sizeIsFullyOnCard(point, result)) {
    return {
      line: `Measured on this computer: ${size} runs partly on the processor.`,
      replacesStaticReason: true,
    };
  }

  return {
    line: `Measured on this computer: ${size} stays on the graphics card.`,
    replacesStaticReason: false,
  };
}

function taggedModel(model: string): string {
  return model.includes(":") ? model : `${model}:latest`;
}
