import { expect, test, type Page, type Route } from "@playwright/test";
import { mkdirSync } from "node:fs";
import { join } from "node:path";
import { json, useFleetMocks } from "./support/mock";

useFleetMocks(test);

const SETTINGS = [
  { name: "temperature", kind: "number", affectsPlanRuns: true, note: "Plan workers send no temperature, so this value is what they use. Only the routing call sets its own." },
  { name: "top_p", kind: "number", affectsPlanRuns: true, note: "Plan workers send no top-p, so this value applies to them." },
  { name: "top_k", kind: "integer", affectsPlanRuns: true, note: "Plan workers send no top-k, so this value applies to them." },
  { name: "min_p", kind: "number", affectsPlanRuns: true, note: "Plan workers send no min-p, so this value applies to them." },
  { name: "repeat_penalty", kind: "number", affectsPlanRuns: true, note: "Plan workers send no repeat penalty, so this value applies to them." },
  { name: "seed", kind: "integer", affectsPlanRuns: true, note: "Plan workers send no seed, so this value applies to them." },
  { name: "stop", kind: "list", affectsPlanRuns: true, note: "Plan workers send no stop sequences, so these apply to them." },
  { name: "num_predict", kind: "integer", affectsPlanRuns: false, note: "Fleet sends its own output limit on every request, which overrides this." },
  { name: "num_ctx", kind: "integer", affectsPlanRuns: false, note: "Fleet sends its own context size on every request, which overrides this." },
  { name: "system", kind: "text", affectsPlanRuns: false, note: "Fleet sends its own instructions with every request, which take the place of a system prompt." },
];

const MODELS: Record<string, string[]> = {
  "worker-a": ["qwen2.5:7b", "llama3.1:8b"],
  "worker-b": ["phi4:14b"],
};

type Variant = {
  id: string; name: string; node: string; baseModel: string; kind: string;
  parameters: Record<string, unknown>; system: string | null; createdUtc: string; toolsSupported: boolean;
};

/** Answers the model lab routes from memory, so the page can be driven without a backend. */
async function mockModelLab(page: Page, options: { variantsError?: string } = {}) {
  const variants: Variant[] = [];
  const posts: unknown[] = [];
  const deletes: string[] = [];
  let nextId = 1;

  await page.route("**/api/model-lab/**", async (route: Route) => {
    const request = route.request();
    const url = new URL(request.url());
    const path = url.pathname.replace("/api/model-lab/", "");

    if (request.method() === "GET" && path === "machines") {
      return json(route, { machines: [{ node: "worker-a", model: "qwen2.5:7b" }, { node: "worker-b", model: "phi4:14b" }] });
    }
    if (request.method() === "GET" && path === "models") {
      return json(route, { models: MODELS[url.searchParams.get("node") ?? ""] ?? [] });
    }
    if (request.method() === "GET" && path === "base") {
      const model = url.searchParams.get("model") ?? "";
      return json(route, {
        node: url.searchParams.get("node"),
        model,
        system: "You are a careful assistant.",
        parameters: { temperature: 0.7, top_k: 40, num_ctx: 4096 },
        capabilities: ["completion", "tools"],
        settings: SETTINGS,
      });
    }
    if (request.method() === "GET" && path === "variants") {
      if (options.variantsError) return json(route, { error: options.variantsError }, 502);
      return json(route, { variants });
    }
    if (request.method() === "POST" && path === "variants") {
      const body = request.postDataJSON();
      posts.push(body);
      const variant: Variant = {
        id: `${nextId++}`.padStart(32, "0"), name: `lab-${body.name}`, node: body.node, baseModel: body.baseModel, kind: "settings",
        parameters: body.parameters ?? {}, system: body.system ?? null, createdUtc: "2026-12-14T09:00:00Z", toolsSupported: true,
      };
      variants.push(variant);
      return json(route, variant, 201);
    }
    if (request.method() === "DELETE" && path.startsWith("variants/")) {
      const id = path.slice("variants/".length);
      deletes.push(id);
      const index = variants.findIndex((variant) => variant.id === id);
      if (index >= 0) variants.splice(index, 1);
      return route.fulfill({ status: 204 });
    }
    return json(route, { error: "Not mocked." }, 404);
  });

  return { posts, deletes };
}

test("the model lab opens from the workbench, makes a variant and deletes it", async ({ page }) => {
  const lab = await mockModelLab(page);
  await page.goto("/");
  await page.getByRole("link", { name: "Model lab", exact: true }).click();
  await expect(page).toHaveURL(/\/model-lab$/);
  // The tabs answer once the page's scripts have run; goto waits for that by itself, a followed link does not.
  await page.waitForLoadState("load");
  await expect(page.getByRole("heading", { name: "Model lab", level: 1 })).toBeVisible();
  await page.getByRole("button", { name: "Answer settings", exact: true }).click();

  await expect(page.getByRole("combobox", { name: "Machine" })).toHaveValue("worker-a");
  await expect(page.getByRole("combobox", { name: "Installed model" })).toHaveValue("qwen2.5:7b");
  await expect(page.locator(".ml-setting-head").getByText("Changes plan runs", { exact: true })).toHaveCount(7);
  await expect(page.locator(".ml-setting-head").getByText("No effect on plan runs", { exact: true })).toHaveCount(3);

  const temperature = page.locator("li.ml-setting").filter({ hasText: "temperature" });
  await expect(temperature.locator(".ml-base-value")).toHaveText("0.7");
  await temperature.getByLabel("New value").fill("0.2");
  await expect(temperature).toContainText("Will be sent with the variant.");

  await page.getByLabel("Variant name").fill("tuned");
  await expect(page.getByText("Saved as lab-tuned.")).toBeVisible();
  await page.getByRole("button", { name: "Create variant", exact: true }).click();
  await expect(page.getByRole("status")).toHaveText("Created lab-tuned on worker-a.");
  expect(lab.posts).toEqual([{ node: "worker-a", baseModel: "qwen2.5:7b", name: "tuned", parameters: { temperature: 0.2 } }]);

  const variant = page.locator("li.ml-variant").filter({ hasText: "lab-tuned" });
  await expect(variant).toContainText("temperature 0.2");
  await expect(variant).toContainText("Tools supported");
  await variant.getByRole("button", { name: "Delete lab-tuned" }).click();
  await expect(variant).toContainText("Delete lab-tuned from worker-a?");
  await variant.getByRole("button", { name: "Delete", exact: true }).click();
  await expect(page.getByText("No variants yet.")).toBeVisible();
  expect(lab.deletes).toHaveLength(1);

  await page.getByRole("link", { name: "Back to chat" }).click();
  await expect(page).toHaveURL(/\/$/);
});

test("a failed variant list says why and can be tried again", async ({ page }) => {
  await mockModelLab(page, { variantsError: "Ollama is not answering on worker-a." });
  await page.goto("/model-lab");
  await page.getByRole("button", { name: "Answer settings", exact: true }).click();
  // The other sections stay mounted and may show their own errors, so the check is limited to the open one.
  await expect(page.locator("#ml-section-answers .ml-notice-error")).toContainText("Could not load the variants. Ollama is not answering on worker-a.");
  await expect(page.locator("#ml-section-answers").getByRole("button", { name: "Try again" })).toBeVisible();
});

const shots = join(process.cwd(), "test-results", "model-lab");

for (const width of [1280, 390]) {
  for (const theme of ["dark", "light"] as const) {
    test(`the model lab page at ${width}px in ${theme} theme`, async ({ page }) => {
      await mockModelLab(page);
      await page.addInitScript((choice) => localStorage.setItem("agent-fleet.theme.v1", choice), theme);
      await page.setViewportSize({ width, height: 900 });
      await page.goto("/model-lab");
      await page.getByRole("button", { name: "Answer settings", exact: true }).click();
      await expect(page.getByRole("combobox", { name: "Installed model" })).toHaveValue("qwen2.5:7b");
      await expect(page.locator("html")).toHaveAttribute("data-theme", theme);
      await page.getByLabel("New value").first().fill("0.2");
      mkdirSync(shots, { recursive: true });
      await page.screenshot({ path: join(shots, `model-lab-${width}-${theme}.png`), fullPage: true });
      const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
      expect(overflow).toBeLessThanOrEqual(0);
    });
  }
}

// The shared tokens stop the body from scrolling, so the page has to scroll itself.
test("the model lab page scrolls when it is taller than the window", async ({ page }) => {
  await mockModelLab(page);
  await page.setViewportSize({ width: 390, height: 500 });
  await page.goto("/model-lab");
  await page.getByRole("button", { name: "Answer settings", exact: true }).click();
  await expect(page.getByRole("combobox", { name: "Installed model" })).toHaveValue("qwen2.5:7b");
  await page.mouse.move(200, 300);
  await page.mouse.wheel(0, 2000);
  await expect.poll(() => page.locator(".ml-page").evaluate((element) => element.scrollTop)).toBeGreaterThan(0);
});
