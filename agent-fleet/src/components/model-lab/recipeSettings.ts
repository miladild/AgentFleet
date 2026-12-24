import type { ModelLabCompression } from "@/wire/modelLab";
import type { RecipeSetting } from "./recipe";

/** What one setting is, in plain words, with the values the server accepts. */
export type SettingText = {
  /** The plain name, and the name specialists use. */
  name: string;
  term: string;
  about: string;
  more: string;
  less: string;
};

/** The words for every setting. All views use these, so a setting is called the same everywhere. */
export const SETTINGS: Record<RecipeSetting, SettingText> = {
  epochs: {
    name: "Times through the examples",
    term: "epochs",
    about: "How often the model reads your examples from start to end.",
    more: "It follows the examples more closely, takes longer, and may start to repeat them word for word.",
    less: "It is done sooner and changes less.",
  },
  maxSteps: {
    name: "Fixed number of steps",
    term: "maximum steps",
    about: "Stops after exactly this many steps, whatever the times through the examples say. Off (0) is right for most runs.",
    more: "It learns for longer, and may read the examples more often than you set.",
    less: "Good for a quick try. The model may not have seen every example.",
  },
  learningRate: {
    name: "How far each step goes",
    term: "learning rate",
    about: "How strongly every step changes the model. The standard value suits most runs.",
    more: "It learns faster, and can forget what it could do before.",
    less: "It learns more slowly and more carefully.",
  },
  maxSeqLength: {
    name: "Longest example",
    term: "maximum sequence length, in tokens",
    about: "Examples that are longer than this are left out completely. 1,000 tokens are about 750 words.",
    more: "Longer examples take part. It needs more graphics memory.",
    less: "It needs less graphics memory. More examples may be left out.",
  },
  loraRank: {
    name: "Room for what it learns",
    term: "LoRA rank",
    about: "The size of the small part that is taught. The model itself stays as it is.",
    more: "It can learn finer differences. It needs a little more graphics memory and more examples.",
    less: "Enough for a tone or a format, and lighter.",
  },
  batchSize: {
    name: "Examples at once",
    term: "batch size",
    about: "How many examples lie on the graphics card at the same time.",
    more: "It can be faster, and needs clearly more graphics memory.",
    less: "It needs less graphics memory and may take longer. The time shown does not count this. The result is about the same.",
  },
  compression: {
    name: "Size of the finished file",
    term: "quantization",
    about: "How much detail the finished file keeps. A smaller file is compressed more.",
    more: "The file is larger, answers more slowly, and is a little more exact.",
    less: "The file is small and quick. This suits most uses.",
  },
  includeBaseline: {
    name: "Keep an untouched copy",
    term: "baseline",
    about: "Also makes the model as it was before learning, so that you can compare the two.",
    more: "You can see what the learning changed. It takes extra time and disk space the first time.",
    less: "It is done sooner, and there is nothing to compare with.",
  },
};

/** The ranges and choices the server accepts, and the values a recipe starts with. */
export const RANGES = {
  epochs: { min: 1, max: 10, start: 3 },
  maxSteps: { min: 0, max: 100000, start: 0 },
  learningRate: { min: 0, max: 0.01, start: 0.0002 },
  maxSeqLength: { min: 256, max: 8192, start: 2048 },
  batchSize: { min: 1, max: 8, start: 2 },
} as const;

export const LORA_RANKS = [8, 16, 32, 64] as const;
export const COMPRESSIONS: readonly { id: ModelLabCompression; name: string }[] = [
  { id: "q4_k_m", name: "Small" },
  { id: "q5_k_m", name: "Medium" },
  { id: "q8_0", name: "Large" },
];

/** The shape of a name the server accepts: 1 to 40 small letters, digits, dots, hyphens and underscores, not starting with a sign. */
export const NAME_LIMIT = 40;
export const NAME_SHAPE = /^[a-z0-9][a-z0-9._-]{0,39}$/;
