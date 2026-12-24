import { expect, test, type Page, type Route } from "@playwright/test";
import { mkdirSync } from "node:fs";
import { join } from "node:path";
import { json, useFleetMocks } from "./support/mock";

useFleetMocks(test);

// A fake key, built by concatenation so no scanner trips on the source. The mock flags text that holds "sk-" the way the backend does.
const FAKE_KEY = "sk-" + "test0123456789abcdefghij";

const FILE_LINES = [
  '{"messages":[{"role":"user","content":"Summarise the run."},{"role":"assistant","content":"Done."}]}',
  '{"messages":[{"role":"user","content":"Use this key ' + FAKE_KEY + '"},{"role":"assistant","content":"I will not store it."}]}',
  '{"messages":[{"role":"user","content":"Name the sprint."},{"role":"assistant","content":"Sprint 12."}]}',
];

const CHATS: Record<string, { title: string; messages: { role: string; content: string }[] }> = {
  c1: {
    title: "Sync planning",
    messages: [
      { role: "user", content: "Plan the sync." },
      { role: "assistant", content: "Here is the plan." },
    ],
  },
  c2: { title: "One-sided", messages: [{ role: "user", content: "Anyone there?" }] },
};

type Example = { index: number; source: "file" | "chat"; chatTitle: string | null; messages: { role: string; content: string }[]; flags: string[] };
type Body = { name?: string; jsonl: string | null; chatIds: string[]; excluded?: number[]; includeFlagged?: number[] };

/** The same derivation the backend does for a preview: file lines first, then the picked chats. */
function derive(body: Body) {
  const examples: Example[] = [];
  const errors: { line: number | null; message: string }[] = [];
  (body.jsonl ?? "").split("\n").forEach((line, position) => {
    if (line.trim() === "") return;
    try {
      const parsed = JSON.parse(line) as { messages: { role: string; content: string }[] };
      examples.push(exampleOf(examples.length, "file", null, parsed.messages));
    } catch {
      errors.push({ line: position + 1, message: "The line is not valid JSON." });
    }
  });
  for (const id of body.chatIds) {
    const chat = CHATS[id];
    if (!chat) continue;
    const roles = new Set(chat.messages.map((message) => message.role));
    if (!roles.has("user") || !roles.has("assistant")) {
      errors.push({ line: null, message: `The chat "${chat.title}" has no user and assistant text, so it cannot be used.` });
      continue;
    }
    examples.push(exampleOf(examples.length, "chat", chat.title, chat.messages));
  }
  return { examples, errors };
}

function exampleOf(index: number, source: "file" | "chat", chatTitle: string | null, messages: { role: string; content: string }[]): Example {
  const secret = messages.some((message) => message.content.includes("sk-"));
  return { index, source, chatTitle, messages, flags: secret ? ["secret"] : [] };
}

/** Answers the model lab and saved-chat routes from memory, so the datasets section runs without a backend. */
async function mockDatasets(page: Page, options: { chats?: boolean } = {}) {
  const datasets: { id: string; name: string; examples: number; createdUtc: string }[] = [];
  const saves: Body[] = [];
  const deletes: string[] = [];
  let nextId = 1;

  await page.route("**/api/sessions", (route: Route) =>
    json(
      route,
      options.chats === false
        ? []
        : [
            { id: "c1", title: "Sync planning", createdAtUtc: "2026-12-10T08:00:00Z", updatedAtUtc: "2026-12-10T09:00:00Z", messageCount: 2 },
            { id: "c2", title: "One-sided", createdAtUtc: "2026-12-11T08:00:00Z", updatedAtUtc: "2026-12-11T09:00:00Z", messageCount: 1 },
          ],
    ),
  );

  await page.route("**/api/model-lab/**", async (route: Route) => {
    const request = route.request();
    const path = new URL(request.url()).pathname.replace("/api/model-lab/", "");

    if (request.method() === "POST" && path === "datasets/preview") {
      return json(route, derive(request.postDataJSON() as Body));
    }
    if (request.method() === "POST" && path === "datasets") {
      const body = request.postDataJSON() as Body;
      saves.push(body);
      const { examples, errors } = derive(body);
      if (errors.length > 0) return json(route, { error: `The input has ${errors.length} problem(s). Remove the picked chats or fix the file, then preview again.` }, 400);
      const kept = examples.filter((example) => !(body.excluded ?? []).includes(example.index) && (example.flags.length === 0 || (body.includeFlagged ?? []).includes(example.index)));
      const record = { id: `${nextId++}`.padStart(32, "0"), name: (body.name ?? "").trim(), examples: kept.length, createdUtc: "2026-12-14T10:00:00Z" };
      datasets.push(record);
      return json(route, record, 201);
    }
    if (request.method() === "GET" && path === "datasets") {
      return json(route, { datasets });
    }
    if (request.method() === "DELETE" && path.startsWith("datasets/")) {
      const id = path.slice("datasets/".length);
      deletes.push(id);
      const index = datasets.findIndex((dataset) => dataset.id === id);
      if (index >= 0) datasets.splice(index, 1);
      return route.fulfill({ status: 204 });
    }
    if (request.method() === "GET" && path === "machines") return json(route, { machines: [] });
    return json(route, { error: "Not mocked." }, 404);
  });

  return { saves, deletes };
}

async function openDatasets(page: Page) {
  await page.goto("/model-lab");
  await page.getByRole("button", { name: "Examples", exact: true }).click();
  await expect(page.getByRole("heading", { name: "Build a dataset", level: 2 })).toBeVisible();
}

async function uploadFile(page: Page, lines: string[]) {
  await page.getByLabel("JSONL file").setInputFiles({ name: "train.jsonl", mimeType: "application/x-ndjson", buffer: Buffer.from(lines.join("\n")) });
  await expect(page.getByText("Using train.jsonl.")).toBeVisible();
}

test("datasets: file and chat, review with a flagged example, save, then delete", async ({ page }) => {
  const lab = await mockDatasets(page);
  await openDatasets(page);

  await expect(page.getByText("Nothing from a chat is used unless you pick it.")).toBeVisible();
  await uploadFile(page, FILE_LINES);
  await page.getByRole("checkbox", { name: /Sync planning/ }).check();
  await page.getByRole("button", { name: "Preview", exact: true }).click();

  await expect(page.getByText("4 examples: 3 will be saved, 1 flagged, 0 removed.")).toBeVisible();
  await expect(page.getByText("Only 3 examples.")).toBeVisible();
  const flagged = page.locator("li.ml-example").nth(1);
  await expect(flagged.getByText("Possible secret")).toBeVisible();
  await expect(flagged.locator(".ml-message-text").first()).toContainText("Use this key");

  await flagged.getByRole("button", { name: "Include anyway", exact: true }).click();
  await expect(page.getByText("4 examples: 4 will be saved, 1 flagged, 0 removed.")).toBeVisible();

  await page.locator("li.ml-example").nth(3).getByRole("button", { name: "Remove", exact: true }).click();
  await expect(page.getByText("4 examples: 3 will be saved, 1 flagged, 1 removed.")).toBeVisible();

  await page.getByLabel("Dataset name").fill("Sync runs");
  await page.getByRole("button", { name: "Save 3 examples", exact: true }).click();
  await expect(page.getByRole("status")).toHaveText("Saved Sync runs with 3 examples.");
  expect(lab.saves).toEqual([
    { name: "Sync runs", jsonl: FILE_LINES.join("\n"), chatIds: ["c1"], excluded: [3], includeFlagged: [1] },
  ]);

  const saved = page.locator("li.ml-variant").filter({ hasText: "Sync runs" });
  await expect(saved).toContainText("3 examples");
  await saved.getByRole("button", { name: "Delete Sync runs" }).click();
  await expect(saved).toContainText("Delete the dataset Sync runs?");
  await saved.getByRole("button", { name: "Delete", exact: true }).click();
  await expect(page.getByText("No saved datasets yet.")).toBeVisible();
  expect(lab.deletes).toHaveLength(1);
});

test("a problem in the input shows each line and keeps save disabled", async ({ page }) => {
  await mockDatasets(page);
  await openDatasets(page);

  await uploadFile(page, [FILE_LINES[0], "not json"]);
  await page.getByRole("button", { name: "Preview", exact: true }).click();

  await expect(page.getByText("1 problem in the input.")).toBeVisible();
  await expect(page.getByText("Line 2: The line is not valid JSON.")).toBeVisible();
  await page.getByLabel("Dataset name").fill("Broken");
  await expect(page.getByRole("button", { name: /^Save/ })).toBeDisabled();
});

test("a picked chat with one side only is reported, and a change to the input clears the review", async ({ page }) => {
  await mockDatasets(page);
  await openDatasets(page);

  await page.getByRole("checkbox", { name: /One-sided/ }).check();
  await page.getByRole("button", { name: "Preview", exact: true }).click();
  await expect(page.getByText('The chat "One-sided" has no user and assistant text, so it cannot be used.')).toBeVisible();

  await page.getByRole("checkbox", { name: /Sync planning/ }).check();
  await expect(page.getByText("1 problem in the input.")).toHaveCount(0);
  await expect(page.getByRole("heading", { name: "Review", level: 2 })).toHaveCount(0);
});

const shots = join(process.cwd(), "test-results", "model-lab");

for (const width of [1280, 390]) {
  for (const theme of ["dark", "light"] as const) {
    test(`the datasets section at ${width}px in ${theme} theme`, async ({ page }) => {
      await mockDatasets(page);
      await page.addInitScript((choice) => localStorage.setItem("agent-fleet.theme.v1", choice), theme);
      await page.setViewportSize({ width, height: 900 });
      await page.goto("/model-lab");
      await page.getByRole("button", { name: "Examples", exact: true }).click();
      await uploadFile(page, FILE_LINES);
      await page.getByRole("checkbox", { name: /Sync planning/ }).check();
      await page.getByRole("button", { name: "Preview", exact: true }).click();
      await expect(page.getByText("4 examples: 3 will be saved, 1 flagged, 0 removed.")).toBeVisible();
      await expect(page.locator("html")).toHaveAttribute("data-theme", theme);
      mkdirSync(shots, { recursive: true });
      await page.screenshot({ path: join(shots, `datasets-${width}-${theme}.png`), fullPage: true });
      const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
      expect(overflow).toBeLessThanOrEqual(0);
    });
  }
}
