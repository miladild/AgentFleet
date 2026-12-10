import assert from "node:assert/strict";
import { readdirSync, readFileSync } from "node:fs";
import { test } from "node:test";
import { DEFAULT_LIVE_THEME, LIVE_THEMES } from "./liveTheme.ts";

// Reads the colour tokens of every live theme straight from live.css and the files under themes/, and checks that the
// text tokens meet the WCAG AA ratio for small text (4.5:1) on the surfaces they are drawn on. A theme block only
// replaces tokens, so each theme is the default block with its own tokens on top. Translucent surfaces are laid over the theme's background first.

const themeDir = new URL("./themes/", import.meta.url);
const css = [readFileSync(new URL("./live.css", import.meta.url), "utf8")]
  .concat(readdirSync(themeDir).filter((name) => name.endsWith(".css")).map((name) => readFileSync(new URL(name, themeDir), "utf8")))
  .join("\n");

function tokensOf(block) {
  const tokens = {};
  for (const match of block.matchAll(/(--[\w-]+)\s*:\s*([^;]+);/g)) tokens[match[1]] = match[2].trim();
  return tokens;
}

function blockAfter(selector) {
  const start = css.indexOf(`${selector} {`);
  assert.notEqual(start, -1, `live.css has no block for ${selector}`);
  return css.slice(start, css.indexOf("}", start));
}

function parseColor(value) {
  const hex = /^#([0-9a-f]{6})$/i.exec(value);
  if (hex) return [0, 2, 4].map((i) => parseInt(hex[1].slice(i, i + 2), 16)).concat(1);
  const rgba = /^rgba?\(\s*([\d.]+)\s*,\s*([\d.]+)\s*,\s*([\d.]+)\s*(?:,\s*([\d.]+)\s*)?\)$/i.exec(value);
  if (rgba) return [Number(rgba[1]), Number(rgba[2]), Number(rgba[3]), rgba[4] === undefined ? 1 : Number(rgba[4])];
  throw new Error(`Unsupported colour ${value}`);
}

function over(color, base) {
  const alpha = color[3];
  return [0, 1, 2].map((i) => color[i] * alpha + base[i] * (1 - alpha));
}

function luminance(rgb) {
  const [r, g, b] = rgb.map((v) => v / 255).map((v) => (v <= 0.04045 ? v / 12.92 : ((v + 0.055) / 1.055) ** 2.4));
  return 0.2126 * r + 0.7152 * g + 0.0722 * b;
}

function contrast(a, b) {
  const [high, low] = [luminance(a), luminance(b)].sort((x, y) => y - x);
  return (high + 0.05) / (low + 0.05);
}

const base = tokensOf(blockAfter(".live-root"));
const themes = Object.fromEntries(LIVE_THEMES.map(({ id }) => [
  id,
  id === DEFAULT_LIVE_THEME ? base : { ...base, ...tokensOf(blockAfter(`html[data-live-theme="${id}"] .live-root`)) },
]));

const TEXT = ["--fg", "--fg-dim", "--muted"];
const SURFACES = ["--bg", "--panel", "--panel-solid", "--node-bg"];

for (const [name, tokens] of Object.entries(themes)) {
  test(`the ${name} theme's text tokens read at 4.5:1 or better on its background and panels`, (t) => {
    const background = over(parseColor(tokens["--bg"]), [0, 0, 0]);
    const failures = [];
    for (const surfaceToken of SURFACES) {
      const surface = over(parseColor(tokens[surfaceToken]), background);
      for (const textToken of TEXT) {
        const ratio = contrast(over(parseColor(tokens[textToken]), surface), surface);
        t.diagnostic(`${textToken} on ${surfaceToken}: ${ratio.toFixed(2)}`);
        if (ratio < 4.5) failures.push(`${textToken} ${tokens[textToken]} on ${surfaceToken} ${tokens[surfaceToken]}: ${ratio.toFixed(2)}`);
      }
    }
    assert.deepEqual(failures, []);
  });
}
