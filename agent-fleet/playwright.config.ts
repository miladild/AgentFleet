import { defineConfig } from "@playwright/test";

// Another port lets two checkouts run the browser tests at the same time.
const port = process.env.E2E_PORT ?? "3101";

export default defineConfig({
  testDir: "./e2e",
  fullyParallel: false,
  workers: 1,
  reporter: "list",
  use: {
    baseURL: `http://127.0.0.1:${port}`,
    browserName: "chromium",
    // A browser that is installed already, such as "chrome", in place of the one Playwright downloads.
    channel: process.env.E2E_CHANNEL,
    headless: true,
    trace: "retain-on-failure",
  },
  webServer: {
    command: "npm run dev:ui",
    url: `http://127.0.0.1:${port}`,
    env: {
      PORT: port,
      FLEET_WEB_HOST: "127.0.0.1",
      AGENT_URL: "http://127.0.0.1:9/",
    },
    timeout: 120_000,
    reuseExistingServer: false,
  },
});
