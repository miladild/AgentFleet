import assert from "node:assert/strict";
import { test } from "node:test";
import { gbText, minutesText } from "./figures.ts";

test("sizes and times are written for people", () => {
  assert.deepEqual([0, 0.04, 0.39, 16, 10.24, 412.4, 1200].map(gbText), ["0 GB", "40 MB", "0.4 GB", "16 GB", "10.2 GB", "412 GB", "1,200 GB"]);
  assert.deepEqual([0.4, 34.6, 90, 120, 135].map(minutesText), ["about 1 minute", "about 35 minutes", "about 1.5 hours", "about 2 hours", "about 2.3 hours"]);
});
