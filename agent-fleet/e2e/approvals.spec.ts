import { expect, test } from "@playwright/test";
import { json, routeJson, useFleetMocks } from "./support/mock";

useFleetMocks(test);

const approvalId = "d".repeat(32);
const waitingApproval = {
  id: approvalId,
  contextId: "e2e-context",
  tool: "run_command",
  arguments: JSON.stringify({ command: "npm test" }),
  requestedAtUtc: "2026-10-14T10:00:00.000Z",
  expiresAtUtc: "2026-10-14T10:02:00.000Z",
  secondsLeft: 120,
};

test("a chat tool call that waits for approval is shown and can be approved", async ({ page }) => {
  let pending = [waitingApproval];
  await page.route("**/api/approvals", (route) => json(route, pending));
  await page.route(`**/api/approvals/${approvalId}/approve`, (route) => {
    pending = [];
    return json(route, { decided: true });
  });

  await page.goto("/");

  const prompts = page.getByRole("region", { name: "Approval requests" });
  await expect(prompts.getByText("npm test", { exact: true })).toBeVisible();
  await expect(prompts.getByRole("timer")).toContainText("Time left");
  const approved = page.waitForRequest((request) => request.method() === "POST" && request.url().endsWith(`/api/approvals/${approvalId}/approve`));
  await prompts.getByRole("button", { name: "Approve", exact: true }).click();
  expect((await approved).method()).toBe("POST");
  await expect(prompts).toHaveCount(0);
});

test("a waiting chat tool call is also shown on the live page", async ({ page }) => {
  await routeJson(page, "**/api/approvals", [waitingApproval]);

  await page.goto("/live");

  await expect(page.getByRole("region", { name: "Approval requests" }).getByText("npm test", { exact: true })).toBeVisible();
});

for (const layout of ["workbench", "focus", "inbox"]) {
  test(`a waiting chat tool call is shown in the ${layout} layout`, async ({ page }) => {
    await page.addInitScript(
      ([key, value]) => {
        if (!localStorage.getItem(key)) localStorage.setItem(key, value);
      },
      ["agent-fleet.layout.v1", layout],
    );
    await routeJson(page, "**/api/approvals", [waitingApproval]);

    await page.goto("/");

    await expect(page.locator("html")).toHaveAttribute("data-layout", layout);
    await expect(page.getByRole("region", { name: "Approval requests" }).getByText("npm test", { exact: true })).toBeVisible();
  });
}

test("an approval that was answered elsewhere leaves the card hidden without an error", async ({ page }) => {
  // Still listed on purpose: the page must not bring back a card the user has answered because a 404 came back.
  await routeJson(page, "**/api/approvals", [waitingApproval]);
  await page.route(`**/api/approvals/${approvalId}/reject`, (route) => route.fulfill({ status: 404, contentType: "text/plain", body: "Not found" }));

  await page.goto("/");

  const prompts = page.getByRole("region", { name: "Approval requests" });
  await prompts.getByRole("button", { name: "Reject", exact: true }).click();
  await expect(prompts).toHaveCount(0);
  await expect(page.getByText("Could not send your answer")).toHaveCount(0);
});

test("a failed answer puts the card back with a message", async ({ page }) => {
  await routeJson(page, "**/api/approvals", [waitingApproval]);
  await page.route(`**/api/approvals/${approvalId}/approve`, (route) => route.fulfill({ status: 500, contentType: "text/plain", body: "Internal Server Error" }));

  await page.goto("/");

  const prompts = page.getByRole("region", { name: "Approval requests" });
  await prompts.getByRole("button", { name: "Approve", exact: true }).click();
  await expect(prompts.getByText("Could not send your answer. Try again.")).toBeVisible();
  await expect(prompts.getByText("npm test", { exact: true })).toBeVisible();
});

test("the Tools tab shows the default approval level and saves another one, leaving the wait as it was", async ({ page }) => {
  await page.goto("/");
  await page.getByRole("button", { name: "Config", exact: true }).click();
  await page.getByRole("button", { name: "Tools", exact: true }).click();

  const commandsAndHttp = page.getByRole("radio", { name: /Commands and HTTP/ });
  const allChanges = page.getByRole("radio", { name: /All changes/ });
  await expect(commandsAndHttp).toBeChecked();
  await expect(allChanges).not.toBeChecked();
  const saveRequest = page.waitForRequest((request) => request.url().endsWith("/api/fleet-config") && request.method() === "PUT");
  await allChanges.check();
  const body = (await saveRequest).postDataJSON();

  expect(body.chatApprovals).toEqual({ mode: "all", enabled: true, timeoutSeconds: 240 });
  expect(body.nodes).toBeUndefined();
  await expect(page.getByText("Saved. Ask before every tool that is not read-only or fleet bookkeeping, including connected tools.")).toBeVisible();
  await expect(allChanges).toBeChecked();
});

test("turning chat approvals on does not hide unsaved machine edits", async ({ page }) => {
  await page.goto("/");
  await page.getByRole("button", { name: "Config", exact: true }).click();
  await page.getByRole("button", { name: /^Machines/ }).click();
  await page.getByRole("button", { name: "Edit", exact: true }).first().click();
  await page.getByRole("combobox", { name: "Caveman response style" }).first().selectOption("lite");

  await page.getByRole("button", { name: "Tools", exact: true }).click();
  await expect(page.getByText("Unsaved changes: see the Machines or Run limits tab.")).toBeVisible();
  await page.getByRole("radio", { name: /All changes/ }).check();
  await expect(page.getByText("Saved. Ask before every tool that is not read-only or fleet bookkeeping, including connected tools.")).toBeVisible();

  await expect(page.getByText("Unsaved changes: see the Machines or Run limits tab.")).toBeVisible();
});

test("a request for the open chat moves out from under a sheet, so it can still be answered", async ({ page }) => {
  const now = new Date().toISOString();
  await routeJson(page, "**/api/plans", []);
  await routeJson(page, "**/api/contexts/*", {}, 404);
  await routeJson(page, "**/api/approvals", [{ ...waitingApproval, contextId: "s-1" }]);
  await routeJson(page, "**/api/sessions", [{ id: "s-1", title: "Run the tests", createdAtUtc: now, updatedAtUtc: now, messageCount: 2 }]);
  await routeJson(page, "**/api/sessions/s-1", {
    id: "s-1",
    title: "Run the tests",
    updatedAtUtc: now,
    messages: [{ id: "m-1", role: "user", content: "run the tests" }, { id: "m-2", role: "assistant", content: "Running them now." }],
  });
  await page.addInitScript(() => localStorage.setItem("fleet-active-session", "s-1"));
  await page.goto("/");
  await expect(page.getByText("Running them now.")).toBeVisible();

  // At the end of its conversation while nothing covers the chat.
  await expect(page.getByRole("group", { name: "Waiting in this chat" }).getByRole("button", { name: "Approve", exact: true })).toBeVisible();

  await page.getByRole("button", { name: "Config", exact: true }).click();
  await expect(page.getByRole("dialog", { name: "Fleet configuration" })).toBeVisible();
  const prompts = page.getByRole("region", { name: "Approval requests" });
  const approved = page.waitForRequest((request) => request.method() === "POST" && request.url().endsWith(`/api/approvals/${approvalId}/approve`));
  // A real click: it fails if the scrim of the sheet lies over the button.
  await prompts.getByRole("button", { name: "Approve", exact: true }).click();
  await approved;
});
