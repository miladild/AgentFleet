import { expect, test, type Page } from "@playwright/test";
import { routeJson, useFleetMocks } from "./support/mock";

useFleetMocks(test);

test.beforeEach(async ({ page }) => {
  await routeJson(page, "**/api/logs?*", { file: "backend.log", lines: [] });
  await routeJson(page, "**/api/plans", []);
  await routeJson(page, "**/api/contexts/*", {}, 404);
});

const STORAGE_KEY = "agent-fleet.layout.v1";

async function openLayout(page: Page, layout: string) {
  await page.addInitScript(
    ([key, value]) => {
      if (!localStorage.getItem(key)) localStorage.setItem(key, value);
    },
    [STORAGE_KEY, layout],
  );
  await page.goto("/");
  await expect(page.locator("html")).toHaveAttribute("data-layout", layout);
  await expect(page.getByTestId("copilot-add-menu-button")).toBeVisible();
}

async function opensAndCloses(page: Page, button: string | RegExp, dialog: string) {
  await page.getByRole("button", { name: button }).click();
  await expect(page.getByRole("dialog", { name: dialog })).toBeVisible();
  await page.keyboard.press("Escape");
  await expect(page.getByRole("dialog", { name: dialog })).toBeHidden();
}

for (const layout of ["workbench", "focus", "inbox"]) {
  test(`every panel and switch is reachable in the ${layout} layout`, async ({ page }) => {
    await openLayout(page, layout);

    await opensAndCloses(page, /^Config$/, "Fleet configuration");
    await opensAndCloses(page, layout === "inbox" ? /^All plans/ : /^Plans/, "Plans");
    await opensAndCloses(page, /^Context$/, "Context of this chat");
    await opensAndCloses(page, /^(Help)$/, "How to use Agent Fleet");
    await opensAndCloses(page, /^Logs$/, "Backend log");
    await expect(page.getByRole("button", { name: /^Hub mode:/ })).toBeVisible();
    await expect(page.getByRole("button", { name: /^Plan mode:/ })).toBeVisible();
    await expect(page.getByRole("button", { name: "New chat" })).toBeVisible();
    await expect(page.getByRole("link", { name: /^Live view/ })).toBeVisible();
    await expect(page.getByRole("group", { name: "Colour theme" })).toBeVisible();

    if (layout === "focus") await page.getByRole("button", { name: "Sessions" }).click();
    await expect(page.getByRole("textbox", { name: "Search sessions" })).toBeVisible();
    if (layout === "focus") await page.keyboard.press("Escape");

    if (layout !== "workbench") await page.getByRole("button", { name: /machines answering$/ }).click();
    await expect(page.getByRole("heading", { name: "Recent activity" })).toBeVisible();
  });
}

test("changing the layout keeps what was typed in the chat", async ({ page }) => {
  await openLayout(page, "workbench");
  const message = page.getByPlaceholder("Type a message...");
  await message.fill("half written");

  await page.getByRole("button", { name: "Config", exact: true }).click();
  await page.getByRole("button", { name: "Appearance", exact: true }).click();
  for (const layout of ["Focus", "Inbox", "Workbench"]) {
    await page.getByRole("radio", { name: new RegExp(`^${layout}`) }).check();
    await expect(page.locator("html")).toHaveAttribute("data-layout", layout.toLowerCase());
    await expect(message).toHaveValue("half written");
  }
});

test("thumbs on an answer are sent to the chat's record", async ({ page }) => {
  await page.route("**/api/copilotkit/agent/*/run", async (route) => {
    const { threadId, runId } = route.request().postDataJSON();
    const events = [
      { type: "RUN_STARTED", threadId, runId },
      { type: "TEXT_MESSAGE_START", messageId: "answer-1", role: "assistant" },
      { type: "TEXT_MESSAGE_CONTENT", messageId: "answer-1", delta: "Done." },
      { type: "TEXT_MESSAGE_END", messageId: "answer-1" },
      { type: "RUN_FINISHED", threadId, runId },
    ];
    await route.fulfill({
      status: 200,
      contentType: "text/event-stream",
      body: events.map((event) => `data: ${JSON.stringify(event)}\n\n`).join(""),
    });
  });
  await openLayout(page, "workbench");
  const message = page.getByPlaceholder("Type a message...");
  await message.fill("hello");
  // Enter is pressed again until the chat has taken the message (the box empties): right after the page loads the
  // chat may not be connected yet, and then the message stays in the box.
  await expect(async () => {
    await message.press("Enter");
    await expect(message).toHaveValue("", { timeout: 1000 });
  }).toPass();
  await expect(page.getByText("Done.")).toBeVisible();

  const sent = page.waitForRequest((request) => request.url().includes("/api/contexts/") && request.url().endsWith("/feedback"));
  await page.getByRole("button", { name: "Good response" }).click();
  expect((await sent).postDataJSON()).toEqual({ rating: "up", messageId: "answer-1", excerpt: "Done." });
});
