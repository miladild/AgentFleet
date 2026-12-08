import assert from "node:assert/strict";
import { test } from "node:test";
import { DEFAULT_LIVE_THEME, LIVE_THEME_KEY, themeFromStorage } from "./liveTheme.ts";

test("a theme picked in another tab is taken from the storage event, not from this page", () => {
  assert.equal(themeFromStorage(LIVE_THEME_KEY, "paper"), "paper");
  assert.equal(themeFromStorage(LIVE_THEME_KEY, "dusk"), "dusk");
});

test("an unknown or removed stored theme falls back to the default, and other keys are ignored", () => {
  assert.equal(themeFromStorage(LIVE_THEME_KEY, "sparkly"), DEFAULT_LIVE_THEME);
  assert.equal(themeFromStorage(LIVE_THEME_KEY, null), DEFAULT_LIVE_THEME);
  assert.equal(themeFromStorage(null, null), DEFAULT_LIVE_THEME);
  assert.equal(themeFromStorage("something-else", "paper"), null);
});
