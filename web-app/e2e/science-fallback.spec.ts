import { expect as baseExpect, test, type Page } from "@playwright/test";

// Vite dev serves unbundled modules: a cold lazy route can take several seconds in a fresh context.
const expect = baseExpect.configure({ timeout: 15_000 });
test.describe.configure({ timeout: 60_000 });

const API = /\/api\/v2\//;
const SNAPSHOT = /\/scientific-(elements|compounds)[^/]*\.json/;

/** Collects the snapshot files the page fetches (Vite dev also imports a small module per file: its URL). */
function countSnapshotLoads(page: Page) {
  const loads: string[] = [];
  page.on("request", (request) => {
    const file = SNAPSHOT.exec(request.url())?.[1];
    if (file && request.resourceType() === "fetch") loads.push(file);
  });
  return loads;
}

const heading = (page: Page, name: string) => page.getByRole("heading", { level: 1, name });

/** `useScience`: the API is the source; the snapshot is fetched only when a request fails. */
test.describe("science data source", () => {
  test("a healthy API never costs the visitor the snapshot, and a list is one request", async ({ page }) => {
    const snapshot = countSnapshotLoads(page);
    const lists: string[] = [];
    page.on("request", (request) => {
      if (/\/api\/v2\/(elements|compounds)\?/.test(request.url())) lists.push(new URL(request.url()).pathname);
    });
    await page.goto("/element/fe");
    await expect(heading(page, "Demir (Fe)")).toBeVisible();
    await expect(page.locator("#compounds li").first()).toBeVisible();
    await page.goto("/periodic");
    await expect(page.locator('[data-symbol="Fe"]').first()).toBeVisible();
    await page.waitForLoadState("networkidle");
    expect(lists).toEqual(["/api/v2/compounds", "/api/v2/elements"]);
    expect(snapshot).toEqual([]);
  });

  for (const [name, failure] of [
    ["no connection", null],
    ["502 from the gateway", 502],
    ["429", 429],
  ] as const) {
    test(`${name}: records and lists come from the snapshot`, async ({ page }) => {
      const snapshot = countSnapshotLoads(page);
      await page.route(API, (route) => (failure ? route.fulfill({ status: failure, body: "" }) : route.abort()));
      await page.goto("/element/fe");
      await expect(heading(page, "Demir (Fe)")).toBeVisible();
      await expect(page.locator("#compounds li").first()).toBeVisible();
      expect(snapshot.sort()).toEqual(["compounds", "elements"]);
      await page.goto("/compound/h2o");
      await expect(heading(page, "Su (H₂O)")).toBeVisible();
      await page.goto("/periodic");
      // English names are only in the records, not in the built-in table.
      await page.getByRole("searchbox", { name: "Element ara" }).fill("tungsten");
      await expect(page.locator('[data-symbol="W"]').first()).toBeVisible();
    });
  }

  test("a 404 is 'not found', even for a record the snapshot knows", async ({ page }) => {
    const snapshot = countSnapshotLoads(page);
    await page.route(API, (route) => route.fulfill({ status: 404, json: { status: 404 } }));
    await page.goto("/element/fe");
    await expect(heading(page, "Kayıt bulunamadı")).toBeVisible();
    expect(snapshot).toEqual([]);
  });

  test("when neither source answers, the page keeps a working retry", async ({ page }) => {
    await page.route(API, (route) => route.abort());
    await page.route(SNAPSHOT, (route) =>
      route.request().resourceType() === "fetch" ? route.abort() : route.continue(),
    );
    await page.goto("/element/fe");
    await expect(heading(page, "Kayıt yüklenemedi")).toBeVisible();
    await page.unroute(API);
    await page.getByRole("button", { name: "Yeniden dene" }).click();
    await expect(heading(page, "Demir (Fe)")).toBeVisible();
  });
});
