/*
  Stands in for "shiki" (see next.config.ts). The chat library colours every code block of a chat from one shared
  highlighter promise, so opening a long chat coloured them all in one task and the page did not respond meanwhile.
  Here each block is coloured in a task of its own; it shows as plain text until then, as it already did.
*/
import { createHighlighter as createShared } from "shiki/bundle/full";
import { inTurns } from "./inTurns";

export * from "shiki/bundle/full";
// The plain package also offers the engines, which the bundle leaves out.
export * from "shiki/engine/javascript";
export * from "shiki/engine/oniguruma";
export const createHighlighter = inTurns(createShared);
