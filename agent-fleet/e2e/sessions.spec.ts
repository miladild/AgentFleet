import { expect, test, type Page } from "@playwright/test";
import { json, routeJson, useFleetMocks } from "./support/mock";

useFleetMocks(test);

const now = new Date().toISOString();
type Call = { method: string; path: string; body?: { title: string; messages: { content?: unknown }[] } };

/** A small sessions backend: three saved chats, and every call to it recorded. */
/** `beforeLoad` adds routes that answer ahead of this backend. */
async function openWithSessions(page: Page, beforeLoad: () => Promise<unknown> = async () => {}) {
  const calls: Call[] = [];
  const saved = new Map<string, { id: string; title: string; messages: unknown[] }>();
  for (let i = 0; i < 3; i++) saved.set(`s-${i}`, { id: `s-${i}`, title: `Session ${i}`, messages: [{ id: `m-${i}`, role: "user", content: `question ${i}` }] });

  await routeJson(page, "**/api/plans", []);
  await routeJson(page, "**/api/contexts/*", {}, 404);
  await page.route(/\/api\/sessions(\/[^/?]*)?(\?.*)?$/, async (route) => {
    const request = route.request();
    const path = new URL(request.url()).pathname;
    const method = request.method();
    calls.push({ method, path, body: method === "PUT" ? request.postDataJSON() : undefined });
    if (path === "/api/sessions") {
      return json(route, [...saved.values()].map((s) => ({ id: s.id, title: s.title, createdAtUtc: now, updatedAtUtc: now, messageCount: s.messages.length })));
    }
    const id = decodeURIComponent(path.split("/").pop()!);
    if (method === "GET") return saved.has(id) ? json(route, { ...saved.get(id), updatedAtUtc: now }) : json(route, {}, 404);
    if (method === "DELETE") {
      saved.delete(id);
      return json(route, {});
    }
    const body = request.postDataJSON();
    saved.set(id, { id, title: body.title, messages: body.messages });
    return json(route, { id, title: body.title, createdAtUtc: now, updatedAtUtc: now, messageCount: body.messages.length });
  });

  await beforeLoad();
  await page.goto("/");
  await expect(page.getByTestId("copilot-add-menu-button")).toBeVisible();
  return { calls, rows: page.locator(".sess-row") };
}

/** Opens a saved chat; the click is repeated until the chat is ready to take it. */
async function openChat(page: Page, title: string, text: string) {
  await expect(async () => {
    await page.getByRole("button", { name: title }).click();
    await expect(page.getByText(text, { exact: true })).toBeVisible({ timeout: 1000 });
  }).toPass();
}

async function deleteRow(page: Page, title: string) {
  const row = page.locator(".sess-row", { hasText: title });
  await row.hover();
  await row.getByRole("button", { name: "Delete session" }).click();
}

test("Undo after deleting the open chat brings it back, open, and nothing is deleted", async ({ page }) => {
  const { calls, rows } = await openWithSessions(page);
  await openChat(page, "Session 0", "question 0");

  await deleteRow(page, "Session 0");
  await expect(rows).toHaveCount(2);
  await expect(page.getByText("question 0", { exact: true })).toBeHidden();

  await page.getByRole("button", { name: "Undo" }).click();
  await expect(rows).toHaveCount(3);
  await expect(page.getByText("question 0", { exact: true })).toBeVisible();
  await expect(page.locator(".sess-row.current")).toHaveText(/Session 0/);

  await page.waitForTimeout(5500);
  expect(calls.filter((call) => call.method === "DELETE")).toEqual([]);
});

test("two deletes in a row both reach the backend once, across a layout change", async ({ page }) => {
  const { calls, rows } = await openWithSessions(page);
  await deleteRow(page, "Session 0");
  await deleteRow(page, "Session 1");
  await expect(rows).toHaveCount(1);

  await page.getByRole("button", { name: "Config", exact: true }).click();
  await page.getByRole("button", { name: "Appearance", exact: true }).click();
  await page.getByRole("radio", { name: /^Focus/ }).check();
  await expect(page.locator("html")).toHaveAttribute("data-layout", "focus");

  await expect.poll(() => calls.filter((call) => call.method === "DELETE").map((call) => call.path).sort(), { timeout: 10_000 })
    .toEqual(["/api/sessions/s-0", "/api/sessions/s-1"]);
  await page.waitForTimeout(500);
  expect(calls.filter((call) => call.method === "DELETE")).toHaveLength(2);
});

test("an answer that arrived just before another chat was opened is still saved", async ({ page }) => {
  let threadId = "";
  await page.route("**/api/copilotkit/agent/*/run", async (route) => {
    const { threadId: thread, runId } = route.request().postDataJSON();
    threadId = thread;
    const events = [
      { type: "RUN_STARTED", threadId: thread, runId },
      { type: "TEXT_MESSAGE_START", messageId: "answer-1", role: "assistant" },
      { type: "TEXT_MESSAGE_CONTENT", messageId: "answer-1", delta: "The tests pass." },
      { type: "TEXT_MESSAGE_END", messageId: "answer-1" },
      { type: "RUN_FINISHED", threadId: thread, runId },
    ];
    await route.fulfill({ status: 200, contentType: "text/event-stream", body: events.map((event) => `data: ${JSON.stringify(event)}\n\n`).join("") });
  });
  const { calls } = await openWithSessions(page);

  const message = page.getByPlaceholder("Type a message...");
  await message.fill("run the tests");
  // Enter is pressed again until the chat has taken the message (the box empties).
  await expect(async () => {
    await message.press("Enter");
    await expect(message).toHaveValue("", { timeout: 1000 });
  }).toPass();
  await expect(page.getByText("The tests pass.")).toBeVisible();
  // At once, well inside the autosave's wait.
  await page.getByRole("button", { name: "Session 1" }).click();
  await expect(page.getByText("question 1", { exact: true })).toBeVisible();

  await expect.poll(() => {
    const saves = calls.filter((call) => call.method === "PUT" && call.path === `/api/sessions/${threadId}`);
    return saves.some((call) => JSON.stringify(call.body?.messages).includes("The tests pass."));
  }).toBe(true);
  // The early save is for the chat being left: the chat now open stays the one that was picked.
  await page.waitForTimeout(1200);
  await expect(page.locator(".sess-row.current")).toHaveText(/Session 1/);
});

/** Holds the answer for one saved chat back until it is released, then hands it to the backend above. */
async function holdChat(page: Page, id: string, onAsked: () => void = () => {}) {
  let release = () => {};
  const released = new Promise<void>((resolve) => (release = resolve));
  await page.route(`**/api/sessions/${id}`, async (route) => {
    if (route.request().method() === "GET") {
      onAsked();
      await released;
    }
    await route.fallback();
  });
  return release;
}

test("a chat deleted while it is opening does not arrive, and Undo opens it", async ({ page }) => {
  const { calls, rows } = await openWithSessions(page);
  await openChat(page, "Session 0", "question 0");
  const release = await holdChat(page, "s-1");

  await page.getByRole("button", { name: "Session 1" }).click();
  await deleteRow(page, "Session 1");
  const answered = page.waitForResponse("**/api/sessions/s-1");
  release();
  await answered;
  await page.waitForTimeout(1200);
  await expect(page.getByText("question 1", { exact: true })).toBeHidden();
  await expect(rows).toHaveCount(2);
  expect(calls.filter((call) => call.method === "PUT" && call.path === "/api/sessions/s-1")).toEqual([]);

  await page.getByRole("button", { name: "Undo" }).click();
  await expect(page.getByText("question 1", { exact: true })).toBeVisible();
});

test("a chat picked while the last one is still being resumed stays on screen", async ({ page }) => {
  await page.addInitScript(() => localStorage.setItem("fleet-active-session", "s-0"));
  let asked = false;
  let release = () => {};
  await openWithSessions(page, async () => {
    release = await holdChat(page, "s-0", () => (asked = true));
  });
  await expect.poll(() => asked).toBe(true);

  await openChat(page, "Session 1", "question 1");
  const answered = page.waitForResponse("**/api/sessions/s-0");
  release();
  await answered;
  await page.waitForTimeout(500);
  await expect(page.getByText("question 1", { exact: true })).toBeVisible();
  await expect(page.getByText("question 0", { exact: true })).toBeHidden();
  await expect(page.locator(".sess-row.current")).toHaveText(/Session 1/);
});
