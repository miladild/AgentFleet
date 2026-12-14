import { expect, test, type Page } from "@playwright/test";
import { routeJson, useFleetMocks } from "./support/mock";

useFleetMocks(test);

test.beforeEach(async ({ page }) => {
  await routeJson(page, "**/api/logs?*", { file: "backend.log", lines: [] });
  await routeJson(page, "**/api/plans", []);
  await routeJson(page, "**/api/contexts/*", {}, 404);
});

const STORAGE_KEY = "agent-fleet.layout.v1";

async function openInbox(page: Page) {
  await page.addInitScript(
    ([key, value]) => {
      if (!localStorage.getItem(key)) localStorage.setItem(key, value);
    },
    [STORAGE_KEY, "inbox"],
  );
  await page.goto("/");
  await expect(page.locator("html")).toHaveAttribute("data-layout", "inbox");
  await expect(page.getByTestId("copilot-add-menu-button")).toBeVisible();
}

test("the sessions search and the plans button stay in view on a 1280 by 720 window", async ({ page }) => {
  await page.setViewportSize({ width: 1280, height: 720 });
  await openInbox(page);

  const search = page.getByRole("textbox", { name: "Search sessions" });
  await expect(search).toBeVisible();
  const plans = page.getByRole("button", { name: /^All plans/ });
  await expect(plans).toBeVisible();

  const viewport = page.viewportSize();
  expect(viewport).not.toBeNull();
  for (const box of [await search.boundingBox(), await plans.boundingBox()]) {
    expect(box).not.toBeNull();
    expect(box!.y + box!.height).toBeLessThanOrEqual(viewport!.height);
  }

  // The bottom-left corner is under the dev server's indicator, so no control sits there.
  const corner = { x: 0, y: viewport!.height - 80, width: 80, height: 80 };
  const planBox = await plans.boundingBox();
  const overlaps = planBox!.x < corner.x + corner.width && planBox!.x + planBox!.width > corner.x && planBox!.y + planBox!.height > corner.y;
  expect(overlaps).toBe(false);
});

test("the chat keeps its conversation area beside the inbox column", async ({ page }) => {
  await page.setViewportSize({ width: 1280, height: 720 });
  await openInbox(page);

  await expect(page.getByRole("complementary", { name: "Inbox" })).toBeVisible();
  await expect(page.getByRole("main", { name: "Conversation" })).toBeVisible();
  await expect(page.getByRole("button", { name: "New chat" })).toBeVisible();
  await expect(page.getByRole("button", { name: "Inbox", exact: true })).toBeHidden();
});

test("below 900 pixels the inbox is a drawer opened from the bar", async ({ page }) => {
  await page.setViewportSize({ width: 800, height: 700 });
  await openInbox(page);

  await expect(page.getByRole("complementary", { name: "Inbox" })).toBeHidden();
  await expect(page.getByRole("main", { name: "Conversation" })).toBeVisible();

  await page.getByRole("button", { name: "Inbox", exact: true }).click();
  const drawer = page.getByRole("dialog", { name: "Inbox" });
  await expect(drawer).toBeVisible();
  await expect(drawer.getByRole("textbox", { name: "Search sessions" })).toBeVisible();
  await expect(drawer.getByRole("button", { name: /^All plans/ })).toBeVisible();

  await page.keyboard.press("Escape");
  await expect(drawer).toBeHidden();
});

test("the inbox layout does not scroll sideways on a phone-width window", async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 780 });
  await openInbox(page);

  const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
  expect(overflow).toBeLessThanOrEqual(0);
});

test("on a phone-width window the top bar keeps one row, and what it leaves out is in the inbox drawer", async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 780 });
  await openInbox(page);

  const bar = page.locator(".inbox-bar");
  expect((await bar.boundingBox())!.height).toBeLessThanOrEqual(52);
  expect(await bar.evaluate((node) => node.scrollWidth - node.clientWidth)).toBeLessThanOrEqual(0);
  await expect(page.getByRole("button", { name: "Config", exact: true })).toBeVisible();

  await page.getByRole("button", { name: "Inbox", exact: true }).click();
  const drawer = page.getByRole("dialog", { name: "Inbox" });
  await expect(drawer.getByRole("button", { name: /^Hub mode:/ })).toBeVisible();
  await expect(drawer.getByRole("link", { name: /^Live view/ })).toBeVisible();
  await expect(drawer.getByRole("group", { name: "Colour theme" })).toBeVisible();
  await drawer.getByRole("button", { name: "Logs", exact: true }).click();
  await expect(page.getByRole("dialog", { name: "Backend log" })).toBeVisible();
});

test("a drawer put away by widening the window does not come back when it narrows again", async ({ page }) => {
  await page.setViewportSize({ width: 800, height: 700 });
  await openInbox(page);
  await page.getByRole("button", { name: "Inbox", exact: true }).click();
  await expect(page.getByRole("dialog", { name: "Inbox" })).toBeVisible();

  await page.setViewportSize({ width: 1280, height: 700 });
  await expect(page.getByRole("dialog", { name: "Inbox" })).toBeHidden();
  await page.setViewportSize({ width: 800, height: 700 });
  await expect(page.getByRole("button", { name: "Inbox", exact: true })).toBeVisible();
  await expect(page.getByRole("dialog", { name: "Inbox" })).toBeHidden();
});
