"use client";

import { useEffect, type RefObject } from "react";
import { DASH_STEP_MS, dashOffset } from "./dashMarch";

/**
 * Moves the dashes of the matching SVG strokes under `root`. A CSS animation of stroke-dashoffset runs on the main
 * thread and is recalculated on every frame, even with `steps()`; a timer redraws only the seven times a second the
 * dashes actually move. Nothing moves in a hidden tab or for people who ask for less motion.
 */
export function useDashMarch(root: RefObject<Element | null>, selector: string, active: boolean) {
  useEffect(() => {
    if (!active) return;
    let tick = 0;
    const timer = setInterval(() => {
      if (document.hidden) return;
      const offset = String(dashOffset(++tick));
      root.current?.querySelectorAll<SVGElement>(selector).forEach((stroke) => {
        stroke.style.strokeDashoffset = offset;
      });
    }, DASH_STEP_MS);
    return () => clearInterval(timer);
  }, [root, selector, active]);
}
