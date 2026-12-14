import { expect, test, type Page } from "@playwright/test";
import { routeJson, useFleetMocks } from "./support/mock";

useFleetMocks(test);

const STORAGE_KEY = "agent-fleet.layout.v1";

const sessions = [
  { id: "s-1", title: "Fix the forecast test", createdAtUtc: "2026-09-27T00:00:00.000Z", updatedAtUtc: "2026-09-27T00:00:00.000Z", messageCount: 4 },
  { id: "s-2", title: "Review the health check", createdAtUtc: "2026-09-26T00:00:00.000Z", updatedAtUtc: "2026-09-26T00:00:00.000Z", messageCount: 2 },
];

test.beforeEach(async ({ page }) => {
  await routeJson(page, "**/api/logs?*", { file: "backend.log", lines: [] });
  await routeJson(page, "**/api/plans", []);
  await routeJson(page, "**/api/contexts/*", {}, 404);
});

async function openFocus(page: Page) {
  await page.addInitScript(
    ([key, value]) => {
      if (!localStorage.getItem(key)) localStorage.setItem(key, value);
    },
    [STORAGE_KEY, "focus"],
  );
  await page.goto("/");
  await expect(page.locator("html")).toHaveAttribute("data-layout", "focus");
  await expect(page.getByTestId("copilot-add-menu-button")).toBeVisible();
}

test("Ctrl+K opens the command menu, and Escape closes it", async ({ page }) => {
  await openFocus(page);
  await page.keyboard.press("Control+k");
  const menu = page.getByRole("dialog", { name: "Command menu" });
  await expect(menu).toBeVisible();
  await expect(page.getByRole("combobox", { name: "Search or run a command" })).toBeFocused();

  await page.keyboard.press("Escape");
  await expect(menu).toBeHidden();
});

test("the command button in the top bar opens the same menu", async ({ page }) => {
  await openFocus(page);
  await page.getByRole("button", { name: "Search or run a command (Ctrl+K)" }).click();
  await expect(page.getByRole("dialog", { name: "Command menu" })).toBeVisible();
  await page.keyboard.press("Escape");
  await expect(page.getByRole("dialog", { name: "Command menu" })).toBeHidden();
});

test("typing filters the commands and Enter runs the selected one", async ({ page }) => {
  await openFocus(page);
  await page.keyboard.press("Control+k");
  const input = page.getByRole("combobox", { name: "Search or run a command" });
  await input.fill("theme: light");
  await expect(page.getByRole("option")).toHaveCount(1);
  await input.press("Enter");

  await expect(page.getByRole("dialog", { name: "Command menu" })).toBeHidden();
  await expect(page.locator("html")).toHaveAttribute("data-theme-choice", "light");
});

test("a panel command opens its panel from the menu", async ({ page }) => {
  await openFocus(page);
  await page.keyboard.press("Control+k");
  await page.getByRole("combobox", { name: "Search or run a command" }).fill("context of this chat");
  await page.getByRole("option", { name: /Context of this chat/ }).click();
  await expect(page.getByRole("dialog", { name: "Context of this chat" })).toBeVisible();
  await page.keyboard.press("Escape");
  await expect(page.getByRole("dialog", { name: "Context of this chat" })).toBeHidden();
});

test("the start screen lists the latest chats and opens the full list", async ({ page }) => {
  await routeJson(page, "**/api/sessions", sessions);
  await openFocus(page);
  await expect(page.getByRole("heading", { name: "Pick up where you left off" })).toBeVisible();
  await expect(page.getByRole("button", { name: /Fix the forecast test/ })).toBeVisible();

  await page.getByRole("button", { name: "All 2 chats" }).click();
  await expect(page.getByRole("dialog", { name: "Sessions" })).toBeVisible();
  await expect(page.getByRole("textbox", { name: "Search sessions" })).toBeVisible();
});
