import AxeBuilder from "@axe-core/playwright";
import { expect, test, type Page } from "@playwright/test";
import { findHorizontalOverflow } from "./helpers";

// VER-P0-17 gap 3: the core analyst routes at every viewport project (320, 390, 768, 1024, 1440 wide).
// API calls are stubbed with page.route (no backend); the session is a stored bearer token, which is
// all RequireAuth checks client-side. The server still decides every authorization; this only proves
// layout, keyboard reachability, accessibility and honest empty/error/offline states in a real browser.

const TOKEN_KEY = "veritas_atlas_access_token";
const API_GLOB = "**/api/v1/**";

type AnalystRoute = {
  path: string;
  heading: string;
  /** Makes the page issue its data request, or null when it already loads on mount. */
  request: ((page: Page) => Promise<void>) | null;
  /** False only where the page makes no request without claim input (citation inspector): layout only. */
  surfacesFailure: boolean;
};

const analystRoutes: AnalystRoute[] = [
  {
    path: "/evidence-search",
    heading: "Evidence search",
    request: async (page) => {
      await page.locator("#es-q").fill("budget");
      await page.getByRole("button", { name: "Search", exact: true }).click();
    },
    surfacesFailure: true,
  },
  { path: "/investigations", heading: "Investigations", request: null, surfacesFailure: true },
  { path: "/citation-inspector", heading: "Citation inspector", request: null, surfacesFailure: false },
  { path: "/publication-revisions", heading: "Publication revisions", request: null, surfacesFailure: true },
];

async function signIn(page: Page) {
  await page.addInitScript((key) => window.localStorage.setItem(key, "e2e-stub-token"), TOKEN_KEY);
}

async function expectNoSeriousA11yViolations(page: Page) {
  const results = await new AxeBuilder({ page }).analyze();
  const blocking = results.violations.filter((v) => v.impact === "serious" || v.impact === "critical");
  expect(blocking.map((v) => `${v.id}: ${v.help}`)).toEqual([]);
}

/** Tabs through the page and returns true once focus lands inside the main content landmark. */
async function keyboardReachesMain(page: Page, maxStops = 60): Promise<boolean> {
  for (let i = 0; i < maxStops; i++) {
    await page.keyboard.press("Tab");
    const inside = await page.evaluate(() => {
      const el = document.activeElement;
      return !!el && el !== document.body && !!el.closest("main");
    });
    if (inside) return true;
  }
  return false;
}

for (const { path, heading, request, surfacesFailure } of analystRoutes) {
  test.describe(`analyst route ${path}`, () => {
    test("empty state renders without overflow, is keyboard reachable and has no serious a11y violations", async ({ page }) => {
      await signIn(page);
      await page.route(API_GLOB, (r) => r.fulfill({ json: { items: [], results: [], nextCursor: null } }));
      await page.goto(path);
      await expect(page.getByRole("heading", { level: 1, name: heading })).toBeVisible();
      if (request) await request(page);
      // Control for the failure test below: a successful empty answer shows no danger notice.
      await expect(page.locator(".notice-danger")).toHaveCount(0);
      await expect(page).toHaveURL(new RegExp(`${path}$`));
      expect(await findHorizontalOverflow(page)).toEqual([]);
      expect(await keyboardReachesMain(page)).toBe(true);
      await expectNoSeriousA11yViolations(page);
    });

    test("server error and offline states are surfaced, not shown as success, without overflow", async ({ page }) => {
      await signIn(page);
      await page.route(API_GLOB, (r) => r.fulfill({ status: 500, json: {} }));
      await page.goto(path);
      await expect(page.getByRole("heading", { level: 1, name: heading })).toBeVisible();
      if (request) await request(page);
      if (surfacesFailure) await expect(page.locator(".notice-danger").first()).toBeVisible();
      expect(await findHorizontalOverflow(page)).toEqual([]);
      await expectNoSeriousA11yViolations(page);

      await page.unroute(API_GLOB);
      await page.route(API_GLOB, (r) => r.abort("internetdisconnected"));
      await page.reload();
      await expect(page.getByRole("heading", { level: 1, name: heading })).toBeVisible();
      if (request) await request(page);
      if (surfacesFailure) await expect(page.locator(".notice-danger").first()).toBeVisible();
      expect(await findHorizontalOverflow(page)).toEqual([]);
    });

    test("an unauthenticated deep link is sent to /login with its return path, never rendered", async ({ page }) => {
      let apiCalls = 0;
      await page.route(API_GLOB, (r) => {
        apiCalls++;
        return r.fulfill({ status: 401, json: {} });
      });
      await page.goto(path);
      await expect(page).toHaveURL(new RegExp(`/login\\?returnTo=${encodeURIComponent(path)}`));
      await expect(page.getByRole("heading", { name: "Log in" })).toBeVisible();
      await expect(page.getByRole("heading", { level: 1, name: heading })).toHaveCount(0);
      expect(apiCalls).toBe(0);
    });
  });
}
