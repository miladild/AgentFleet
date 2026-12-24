/* How the model lab writes its estimates: the same figure reads the same in every view. */

/** A size in GB, in MB below a tenth of a GB. */
export function gbText(gb: number): string {
  if (gb <= 0) return "0 GB";
  if (gb < 0.095) return `${Math.max(10, Math.round(gb * 100) * 10)} MB`;
  const text = gb >= 100 ? Math.round(gb).toLocaleString("en-US") : gb.toFixed(1).replace(/\.0$/, "");
  return `${text} GB`;
}

/** "about 35 minutes", or "about 2.5 hours" from an hour and a half. */
export function minutesText(minutes: number): string {
  if (minutes < 1.5) return "about 1 minute";
  if (minutes < 90) return `about ${Math.round(minutes)} minutes`;
  return `about ${(minutes / 60).toFixed(1).replace(/\.0$/, "")} hours`;
}
