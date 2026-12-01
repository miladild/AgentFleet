import { useEffect, useRef } from "react";

const SAMPLES = 24;

/**
 * A packet travelling along a live edge. Measured: moving it with a CSS motion path cost a fifth of the page's main
 * thread, because the browser works the position out on every frame. Here the path is sampled once and the packet
 * moves by transform keyframes, which the graphics card plays without the page's help.
 */
export function PipelinePacket({ d, delay }: { d: string; delay: number }) {
  const dot = useRef<HTMLSpanElement>(null);
  useEffect(() => {
    const element = dot.current;
    if (!element || typeof element.animate !== "function") return;
    const path = document.createElementNS("http://www.w3.org/2000/svg", "path");
    path.setAttribute("d", d);
    const length = path.getTotalLength();
    const keyframes = Array.from({ length: SAMPLES + 1 }, (_, index) => {
      const point = path.getPointAtLength((length * index) / SAMPLES);
      return { transform: `translate(${point.x}px, ${point.y}px)` };
    });
    const animation = element.animate(keyframes, { duration: 1600, delay: delay * 1000, iterations: Infinity, easing: "linear" });
    return () => animation.cancel();
  }, [d, delay]);
  return <span ref={dot} className="live-packet-dot" />;
}
