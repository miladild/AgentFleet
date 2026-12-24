import type { RecipeGoal } from "./recipe";

/**
 * The words for each goal: its name and a line about it for a list of choices, how the workbench's sentence says it ("... to
 * ..."), and what it means for the result.
 */
export const GOAL_WORDS: Record<RecipeGoal, { name: string; about: string; phrase: string; meaning: string }> = {
  tone: {
    name: "Answer the way we do",
    about: "The same tone, length and layout as your own replies.",
    phrase: "answer the way we do",
    meaning: "Teaching is good at this. Around 200 good replies are usually enough to notice it.",
  },
  format: {
    name: "Always answer in the same form",
    about: "For example a fixed list, a table or a short report.",
    phrase: "always answer in the same form",
    meaning: "Teaching is good at this. Every example should have exactly the form you want back.",
  },
  task: {
    name: "Get good at one small job",
    about: "For example writing commit messages or sorting tickets.",
    phrase: "get good at one small job",
    meaning: "This works well when the job is narrow, and the examples show the hard cases too.",
  },
  try: {
    name: "Just try it out",
    about: "The smallest model and a short run, with nothing to lose.",
    phrase: "try things out",
    meaning: "It is done soonest. The answers will not be good: this is for seeing how it all works.",
  },
  facts: {
    name: "Know our documents and facts",
    about: "Teaching is a poor way to do this. Pick it to see why, and what works better.",
    phrase: "know our facts",
    meaning: "",
  },
};

/** The order in which the goals are offered: the one that needs a second thought comes last. */
export const GOAL_ORDER: readonly RecipeGoal[] = ["tone", "format", "task", "try", "facts"];
