import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import test from "node:test";
import {
  compoundBySlug,
  formCompound,
  knownCompounds,
  parseFormula,
} from "../src/services/chemistry.ts";
import { catalogSize, discover, hint, normalizeDiscoveries } from "../src/services/lab.ts";
import { mergeLearning, normalizeLearning } from "../src/services/lessons.ts";

const read = (path) => JSON.parse(readFileSync(new URL(path, import.meta.url), "utf8"));
const records = read("../../compound-service/Element.Services.Compound.Infrastructure/Data/scientific-compounds.json");
const bySlug = new Map(records.map((row) => [row.slug, row]));

test("every scientific record agrees with the lab on atoms, CID and source", () => {
  assert.equal(bySlug.size, records.length);
  assert.equal(new Set(knownCompounds.map((c) => c.slug)).size, records.length);
  const atomsByCid = new Map();
  for (const { slug, formula, cid } of knownCompounds) {
    const record = bySlug.get(slug);
    assert.ok(record, slug);
    assert.ok(Number.isInteger(cid) && cid > 0, slug);
    assert.equal(record.identifiers.pubchem_cid, cid, slug);
    const atoms = parseFormula(formula);
    assert.deepEqual(parseFormula(record.display_formula), atoms, slug);
    assert.deepEqual(Object.fromEntries(record.composition.map(({ symbol, count }) => [symbol, count])), atoms, slug);
    if (atomsByCid.has(cid)) assert.deepEqual(atomsByCid.get(cid), atoms, slug);
    atomsByCid.set(cid, atoms);
    const source = "https://pubchem.ncbi.nlm.nih.gov/compound/" + cid;
    assert.equal(record.external_links.pubchem, source, slug);
    if (record.media.structure) assert.equal(record.media.structure.source_url, source, slug);
  }
  assert.equal(compoundBySlug.xef2.cid, 83674);
  assert.equal(compoundBySlug.of2.cid, 24547);
  assert.notEqual(bySlug.get("xef2").media.structure.url, bySlug.get("of2").media.structure.url);
});

test("following hints on a blank bench unlocks the entire catalogue without a loop", () => {
  let found = [];
  while (found.length < catalogSize) {
    const next = hint(found);
    assert.ok(next);
    const hit = formCompound(parseFormula(next.formula));
    assert.ok(hit.ok, next.slug);
    const updated = discover(found, hit.compound.slug);
    assert.ok(updated.includes(next.slug), next.slug);
    assert.ok(updated.length > found.length, next.slug);
    found = updated;
  }
  assert.deepEqual(new Set(found), new Set(bySlug.keys()));
  assert.equal(hint(found), undefined);
});

test("equivalent spellings survive old notebooks, repeat mixes and device sync", () => {
  for (const pair of [["hcho", "formaldehyde"], ["naclo", "naocl"]]) {
    const old = normalizeLearning({ discoveries: [pair[1]] });
    assert.deepEqual(old.discoveries, pair);
    assert.deepEqual(discover(pair, pair[0]), pair);
    assert.deepEqual(mergeLearning(old, { discoveries: [pair[0]], lessons: [] }), old);
  }
  assert.deepEqual(normalizeDiscoveries(["xef2", "constructor", "unknown"]), ["xef2"]);
});

test("a partial scientific refresh preserves the other records and list order", async () => {
  const { mergeCompoundSnapshot } = await import("../../deploy/scripts/refresh-atlas.mjs");
  const water = { ...bySlug.get("h2o"), refreshed: true };
  const merged = mergeCompoundSnapshot(records, [water], knownCompounds);
  assert.deepEqual(merged.map((row) => row.slug), records.map((row) => row.slug));
  assert.equal(merged.find((row) => row.slug === "h2o"), water);
  assert.equal(merged.find((row) => row.slug === "xef2"), bySlug.get("xef2"));
  const wrong = { ...water, identifiers: { pubchem_cid: 24547 } };
  assert.throws(() => mergeCompoundSnapshot(records, [wrong], knownCompounds), /CID mismatch/);
  assert.throws(() => mergeCompoundSnapshot([], [water], knownCompounds), /Missing/);
});
