import { expect, test } from "@playwright/test";

test("keyless playground searches, paginates and revalidates the selected URL", async ({ page }) => {
  test.setTimeout(60_000);
  await page.goto("/docs");
  const bench = page.locator("#playground");
  const send = bench.getByRole("button", { name: "İsteği gönder" });
  await expect(bench.getByText("HTTP 200", { exact: true })).toBeVisible({ timeout: 20_000 });
  await bench.getByLabel("GET isteği").selectOption("elements");
  await bench.getByLabel("Yanıt alanları").fill("symbol,names.tr");
  await send.click();
  await expect(bench.getByText("118 kayıt · Sayfa 1 / 24")).toBeVisible();
  await bench.getByRole("button", { name: "Sonraki" }).click();
  await expect(bench.getByText("118 kayıt · Sayfa 2 / 24")).toBeVisible();
  await bench.getByLabel("Aranacak değer").fill("bakır");
  await expect(bench.getByText("HTTP 200", { exact: true })).toHaveCount(0);
  await send.click();
  await expect(bench.getByText("1 kayıt · Sayfa 1 / 1")).toBeVisible();
  await expect(bench.locator("pre").last()).toContainText('"Cu"');
  await bench.getByRole("button", { name: "Aynı ETag ile sor" }).click();
  await expect(bench.getByText("HTTP 304", { exact: true })).toBeVisible();
  await bench.getByLabel("GET isteği").selectOption("compounds");
  await bench.getByLabel("Aranacak değer").fill("XeF₂");
  await bench.getByLabel("Yanıt alanları").fill("identifiers.pubchem_cid");
  await send.click();
  await expect(bench.locator("pre").last()).toContainText("83674");
});

test("list form combines a range with a sort and pages through CSV", async ({ page }) => {
  await page.goto("/docs");
  const bench = page.locator("#playground");
  await bench.getByLabel("GET isteği").selectOption("elements");
  await bench.getByRole("button", { name: "Süz, sırala, CSV al" }).click();
  await bench.getByLabel("Yanıt alanları").fill("symbol");
  await bench.getByLabel("Sırala").selectOption("density");
  await bench.getByLabel("Yön").selectOption("-");
  await bench.getByLabel("Aralık").selectOption("density");
  await bench.getByLabel("En az").fill("7,5");
  await bench.getByLabel("Biçim").selectOption("csv");
  await expect(bench.locator("pre").first()).toContainText("sort=-density");
  await expect(bench.locator("pre").first()).toContainText("density_min=7.5");
  await bench.getByRole("button", { name: "İsteği gönder" }).click();
  // Osmium is the densest element with a measured density.
  await expect(bench.locator("pre").last()).toHaveText(/^symbol\s+Os\s+Ir\s/);
  await bench.getByRole("button", { name: "Sonraki" }).click();
  await expect(bench.getByText(/kayıt · Sayfa 2 \//)).toBeVisible();
  await expect(bench.locator("pre").last()).not.toContainText("Os");
});

test("tool forms send charges and arrows percent-encoded", async ({ page }) => {
  await page.goto("/docs");
  const bench = page.locator("#playground");
  const send = bench.getByRole("button", { name: "İsteği gönder" });
  await bench.getByLabel("GET isteği").selectOption("molar-mass");
  await bench.getByLabel(/^Formül/).fill("NH4+");
  await expect(bench.locator("pre").first()).toContainText("formula=NH4%2B");
  await send.click();
  await expect(bench.locator("pre").last()).toContainText('"formula": "NH4^+"');
  await bench.getByLabel("GET isteği").selectOption("balance");
  await bench.getByLabel(/^Denklem/).fill("Fe + O2 -> Fe2O3");
  await send.click();
  await expect(bench.locator("pre").last()).toContainText("4 Fe + 3 O2 -> 2 Fe2O3");
  await bench.getByLabel(/^Denklem/).fill("Fe -> Cu");
  await send.click();
  await expect(bench.getByText("HTTP 422", { exact: true })).toBeVisible();
});

test("every documented example of the reference runs", async ({ page }) => {
  test.setTimeout(60_000);
  await page.goto("/docs");
  for (const id of ["lists", "analysis", "search", "tools"]) {
    const section = page.locator(`#${id}`);
    const examples = section.getByRole("radio");
    await expect(examples.first()).toBeVisible();
    for (const example of await examples.all()) {
      await example.click();
      await section.getByRole("button", { name: "Çalıştır" }).click();
      await expect(section.getByText("HTTP 200", { exact: true })).toBeVisible();
    }
  }
});

test("the about page counts empty sections only when there are any", async ({ page }) => {
  await page.goto("/hakkinda");
  await expect(page.getByRole("heading", { name: "Eksik veri boş kalır" })).toBeVisible();
  await expect(page.locator("main")).not.toContainText("0 element bölümü");
});
