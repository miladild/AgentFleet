import assert from "node:assert/strict";
import { test } from "node:test";
import { LIVE_THEMES } from "./liveTheme.ts";
import { nextIndex, themeMenuOrder } from "./liveThemeMenu.ts";

test("the arrows step through the list and wrap round both ends", () => {
  assert.equal(nextIndex(0, "ArrowDown", 4), 1);
  assert.equal(nextIndex(3, "ArrowDown", 4), 0);
  assert.equal(nextIndex(1, "ArrowUp", 4), 0);
  assert.equal(nextIndex(0, "ArrowUp", 4), 3);
});

test("with nothing highlighted yet, ArrowDown goes to the first row and ArrowUp to the last", () => {
  assert.equal(nextIndex(-1, "ArrowDown", 4), 0);
  assert.equal(nextIndex(-1, "ArrowUp", 4), 3);
});

test("Home and End jump to the first and last row, and other keys leave the highlight alone", () => {
  assert.equal(nextIndex(2, "Home", 4), 0);
  assert.equal(nextIndex(1, "End", 4), 3);
  assert.equal(nextIndex(2, "a", 4), 2);
  assert.equal(nextIndex(2, "Enter", 4), 2);
});

test("an empty list has no row to highlight", () => {
  assert.equal(nextIndex(0, "ArrowDown", 0), -1);
});

test("the picker lists the dark looks first, then the light ones, and every look once", () => {
  const order = themeMenuOrder(LIVE_THEMES).map((theme) => theme.id);
  assert.deepEqual([...order].sort(), LIVE_THEMES.map((theme) => theme.id).sort());
  const tones = themeMenuOrder(LIVE_THEMES).map((theme) => theme.tone);
  const firstLight = tones.indexOf("light");
  assert.ok(firstLight > 0, "there are dark looks");
  assert.ok(tones.slice(firstLight).every((tone) => tone === "light"), `dark after light: ${tones}`);
});
