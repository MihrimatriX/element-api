// Writes src/data/coverage.json: record counts, which element sections have no data
// at all, and the licences of the quoted sources, computed from the bundled snapshots.
import { mkdirSync, readFileSync, writeFileSync } from "node:fs";

const webApp = new URL("../", import.meta.url);
const readJson = (path) => JSON.parse(readFileSync(new URL(path, webApp), "utf8"));

const elements = readJson(
  "../science-service/Data/scientific-elements.json",
);
const compounds = readJson(
  "../science-service/Data/scientific-compounds.json",
);
const records = [...elements, ...compounds];

/** True when the value, or anything nested in it, holds data (not null and not ""). */
const isPopulated = (value) =>
  value != null &&
  (typeof value === "object"
    ? Object.values(value).some(isPopulated)
    : value !== "");

/** Each source the compound records quote, with its licence and the number of records that quote it; most used first. */
const quotedSources = new Map();
for (const credit of compounds.flatMap((record) => record.provenance.quoted_sources)) {
  const known = quotedSources.get(credit.name);
  quotedSources.set(credit.name, { ...credit, records: (known?.records ?? 0) + 1 });
}

const coverage = {
  unavailableElementSections: Object.keys(elements[0]).filter(
    (section) => !elements.some((record) => isPopulated(record[section])),
  ),
  elements: elements.length,
  compounds: compounds.length,
  editorial: records.filter((record) => record.editorial?.summary).length,
  photos: elements.filter((record) => record.media?.photo).length,
  structures: compounds.filter((record) => record.media?.structure).length,
  retrievedAt: [...new Set(records.map((record) => record.provenance.retrieved_at))]
    .sort()
    .join(" / "),
  quotedSources: [...quotedSources.values()].sort(
    (a, b) => b.records - a.records || a.name.localeCompare(b.name),
  ),
};

mkdirSync(new URL("src/data/", webApp), { recursive: true });
writeFileSync(
  new URL("src/data/coverage.json", webApp),
  JSON.stringify(coverage, null, 2) + "\n",
);
