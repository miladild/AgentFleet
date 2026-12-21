/**
 * Resolves after the browser has had a chance to paint what was just drawn. A hidden tab paints nothing and runs no
 * animation frames, so it does not wait longer than a tenth of a second.
 */
export function afterPaint(): Promise<void> {
  return new Promise((resolve) => {
    setTimeout(resolve, 100);
    if (typeof requestAnimationFrame === "function") requestAnimationFrame(() => setTimeout(resolve, 0));
  });
}
