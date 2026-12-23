// The layer rules of docs/adr/0003, read from the import statements: domain ← application ← everything else.
import assert from "node:assert/strict";
import { readdirSync, readFileSync } from "node:fs";
import { dirname, join, posix, relative } from "node:path";
import { describe, it } from "node:test";
import { fileURLToPath } from "node:url";

const SRC = dirname(fileURLToPath(import.meta.url));

/** Production files as "domain/order.ts" → what each one imports: "domain/amounts.ts", "node:crypto", "pg". */
const imports = new Map<string, string[]>();
for (const entry of readdirSync(SRC, { recursive: true, withFileTypes: true })) {
  if (!entry.isFile() || /\.(test|check)\.ts$/.test(entry.name)) continue;
  const path = join(entry.parentPath, entry.name);
  const file = relative(SRC, path).replaceAll("\\", "/");
  if (file.startsWith("testing/")) continue;
  const targets = [...readFileSync(path, "utf8").matchAll(/(?:\bfrom\s*|\bimport\s*\(?\s*)["']([^"']+)["']/g)].map(
    ([, target]) =>
      target.startsWith(".") ? posix.join(posix.dirname(file), target).replace(/\.js$/, ".ts") : target,
  );
  imports.set(file, targets);
}

/** "file → import" for every import of the files in `layer` that `allowed` does not match. */
const violations = (layer: RegExp, allowed: RegExp) =>
  [...imports]
    .filter(([file]) => layer.test(file))
    .flatMap(([file, targets]) => targets.filter((target) => !allowed.test(target)).map((target) => `${file} → ${target}`));

describe("layers", () => {
  it("are found by this scan", () => {
    assert.ok(imports.get("domain/order.ts")?.includes("domain/amounts.ts"));
    assert.ok(imports.get("db/orderStore.ts")?.includes("pg"));
    assert.ok(imports.get("application/orderSaga.ts")?.includes("application/ports.ts"));
  });

  it("domain imports nothing but domain", () => {
    assert.deepEqual(violations(/^domain\//, /^domain\//), []);
  });

  it("application imports only domain, its own ports and Node", () => {
    assert.deepEqual(violations(/^application\//, /^(domain|application)\/|^node:/), []);
  });

  it("routes and message handlers reach the database through a use case", () => {
    assert.deepEqual(
      [...imports]
        .filter(([file]) => /^(routes|saga)\//.test(file))
        .flatMap(([file, targets]) => targets.filter((target) => /^db\/|^pg$/.test(target)).map((target) => `${file} → ${target}`)),
      [],
    );
  });

  it("the wire contract knows the domain and nothing else", () => {
    assert.ok(imports.has("contracts/integrationEvents.ts"));
    assert.deepEqual(violations(/^contracts\//, /^(domain|contracts)\/|^node:/), []);
  });

  it("only the composition root connects one adapter to another", () => {
    const adapters = /^(db|messaging|routes|services)\//;
    const crossings = [...imports]
      .filter(([file]) => adapters.test(file))
      .flatMap(([file, targets]) =>
        targets
          .filter((target) => adapters.test(target) && target.split("/")[0] !== file.split("/")[0])
          .map((target) => `${file} → ${target}`),
      );
    assert.deepEqual(crossings, []);
  });
});
