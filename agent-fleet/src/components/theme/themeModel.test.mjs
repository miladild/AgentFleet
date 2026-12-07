import assert from "node:assert/strict";
import { test } from "node:test";
import { DEFAULT_THEME_CHOICE, THEME_STORAGE_KEY, parseThemeChoice, resolveTheme, themeInitScript } from "./themeModel.ts";

test("a stored choice is read back, and anything else falls back to the dark default", () => {
  assert.equal(parseThemeChoice("light"), "light");
  assert.equal(parseThemeChoice("dark"), "dark");
  assert.equal(parseThemeChoice("system"), "system");
  assert.equal(DEFAULT_THEME_CHOICE, "dark");
  for (const value of [null, undefined, "", "Light", "blue", 1]) assert.equal(parseThemeChoice(value), "dark");
});

test("system follows the colour-scheme preference; the two themes ignore it", () => {
  assert.equal(resolveTheme("system", true), "dark");
  assert.equal(resolveTheme("system", false), "light");
  assert.equal(resolveTheme("light", true), "light");
  assert.equal(resolveTheme("dark", false), "dark");
});

/** Runs the head script against a fake page: a stored value (or a throwing store) and a system preference. */
function runInitScript({ stored, prefersDark = true, storageThrows = false }) {
  const attributes = new Map();
  const classes = new Set(["dark"]);
  const documentElement = {
    setAttribute: (name, value) => attributes.set(name, value),
    classList: { add: (name) => classes.add(name), remove: (name) => classes.delete(name) },
  };
  const localStorage = {
    getItem(key) {
      if (storageThrows) throw new Error("storage is off");
      return key === THEME_STORAGE_KEY ? stored ?? null : null;
    },
  };
  const window = { matchMedia: (query) => ({ matches: query === "(prefers-color-scheme: dark)" && prefersDark }) };
  new Function("document", "localStorage", "window", themeInitScript())({ documentElement }, localStorage, window);
  return { theme: attributes.get("data-theme"), choice: attributes.get("data-theme-choice"), dark: classes.has("dark") };
}

test("the head script draws the stored theme before paint", () => {
  assert.deepEqual(runInitScript({ stored: "light" }), { theme: "light", choice: "light", dark: false });
  assert.deepEqual(runInitScript({ stored: "dark", prefersDark: false }), { theme: "dark", choice: "dark", dark: true });
});

test("the head script settles a system choice against the browser's preference", () => {
  assert.deepEqual(runInitScript({ stored: "system", prefersDark: false }), { theme: "light", choice: "system", dark: false });
  assert.deepEqual(runInitScript({ stored: "system", prefersDark: true }), { theme: "dark", choice: "system", dark: true });
});

test("the head script keeps the dark default when nothing usable is stored or storage is off", () => {
  assert.deepEqual(runInitScript({ stored: null, prefersDark: false }), { theme: "dark", choice: "dark", dark: true });
  assert.deepEqual(runInitScript({ stored: "purple", prefersDark: false }), { theme: "dark", choice: "dark", dark: true });
  assert.deepEqual(runInitScript({ storageThrows: true, prefersDark: false }), { theme: "dark", choice: "dark", dark: true });
});
