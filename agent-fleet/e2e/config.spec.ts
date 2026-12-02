import { expect, test } from "@playwright/test";
import { baseConfig } from "./support/fixtures";
import { json, useFleetMocks } from "./support/mock";

useFleetMocks(test);

test("loads the main fleet UI and machine status", async ({ page }) => {
  await page.goto("/");

  await expect(page.getByText("Coding agents routed across hub.", { exact: true })).toBeVisible();
  await expect(page.getByText("Recent activity", { exact: true })).toBeVisible();
});

test("saves per-machine Caveman and Ponytail style settings", async ({ page }) => {
  await page.goto("/");
  await page.getByRole("button", { name: "Config", exact: true }).click();
  await page.getByRole("button", { name: /^Machines/ }).click();
  await page.getByRole("button", { name: "Edit", exact: true }).first().click();
  await page.getByRole("combobox", { name: "Caveman response style" }).first().selectOption("lite");
  await page.getByRole("combobox", { name: "Ponytail coding style" }).first().selectOption("full");
  const saveRequestPromise = page.waitForRequest((request) => request.url().endsWith("/api/fleet-config") && request.method() === "PUT");
  await page.getByRole("button", { name: "Save", exact: true }).click();
  const saveRequest = await saveRequestPromise;
  const savedNode = saveRequest.postDataJSON().nodes[0];

  await expect(page.getByText("Saved.", { exact: true })).toBeVisible();
  expect(saveRequest.postDataJSON().ifVersion).toBe("fixture-version-1");
  expect(savedNode.caveman).toBe("lite");
  expect(savedNode.ponytail).toBe("full");
  await expect(page.getByRole("combobox", { name: "Caveman response style" }).first()).toHaveValue("lite");
  await expect(page.getByRole("combobox", { name: "Ponytail coding style" }).first()).toHaveValue("full");
});

test("a stale config save shows the conflict and reloads the latest version", async ({ page }) => {
  let conflicted = false;
  await page.route("**/api/fleet-config", async (route) => {
    const request = route.request();
    if (request.method() === "PUT") {
      conflicted = true;
      return json(route, { reason: "The settings changed since you opened them. Reload and try again.", version: "server-version-2" }, 409);
    }
    if (request.method() === "GET" && conflicted) {
      return json(route, { ...baseConfig, version: "server-version-2" });
    }
    return route.fallback();
  });

  await page.goto("/");
  await page.getByRole("button", { name: "Config", exact: true }).click();
  await page.getByRole("button", { name: /^Machines/ }).click();
  await page.getByRole("button", { name: "Edit", exact: true }).first().click();
  await page.getByRole("combobox", { name: "Caveman response style" }).first().selectOption("lite");

  const firstSave = page.waitForRequest((request) => request.url().endsWith("/api/fleet-config") && request.method() === "PUT");
  await page.getByRole("button", { name: "Save", exact: true }).click();
  expect((await firstSave).postDataJSON().ifVersion).toBe("fixture-version-1");
  await expect(page.getByText("The settings changed since you opened them. Reload and try again.", { exact: true })).toBeVisible();

  await page.getByRole("button", { name: "Reload", exact: true }).click();
  await expect(page.getByRole("combobox", { name: "Caveman response style" }).first()).toHaveValue("off");
  await page.getByRole("combobox", { name: "Caveman response style" }).first().selectOption("lite");
  const secondSave = page.waitForRequest((request) => request.url().endsWith("/api/fleet-config") && request.method() === "PUT");
  await page.getByRole("button", { name: "Save", exact: true }).click();
  expect((await secondSave).postDataJSON().ifVersion).toBe("server-version-2");
});
