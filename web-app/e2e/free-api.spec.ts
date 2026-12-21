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
