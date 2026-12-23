import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { describe, it } from "node:test";
import { formatPropertyNumber, propertyLabel, propertySections, sectionCount } from "../src/components/detail/properties.ts";
import { formatPropertyText, licenseLabel, recordNotes } from "../src/components/detail/sourceText.ts";

const readRecords = (kind) =>
  JSON.parse(readFileSync(new URL(`../../science-service/Data/scientific-${kind}.json`, import.meta.url), "utf8"));
const elements = readRecords("elements");
const compounds = readRecords("compounds");
const bySymbol = (symbol) => elements.find((element) => element.symbol === symbol);
/** English words that must not survive on the Turkish page. */
const ENGLISH = /\b(the|of|not|type|axes|layers|stable|solid|liquid|gas|cubic|hexagonal|centered|packed|white|gray|chains|values?|source|per|mole|years?|soft|hard|cast|unknown|ancient)\b/i;

describe("record values in Turkish", () => {
  it("writes very small numbers as powers of ten and leaves the others alone", () => {
    assert.equal(formatPropertyNumber(9.61e-8), "9,61 × 10⁻⁸");
    assert.equal(formatPropertyNumber(-2.5e-12), "-2,5 × 10⁻¹²");
    assert.equal(formatPropertyNumber(0), "0");
    assert.equal(formatPropertyNumber(0.0054), "0,0054");
    assert.equal(formatPropertyNumber(10410000), "10.410.000");
  });

  it("writes half-lives with Turkish units and the digits of the source", () => {
    assert.equal(formatPropertyText("4.463e9 y", "half_life"), "4,463 × 10⁹ yıl");
    assert.equal(formatPropertyText("138.376 d", "half_life"), "138,376 gün");
    assert.equal(formatPropertyText("8.1 h", "half_life"), "8,1 saat");
    assert.equal(formatPropertyText("stable", "half_life"), "kararlı");
  });

  it("translates crystal structures and their conditions, and only in the fields that need it", () => {
    assert.equal(formatPropertyText("body-centered cubic", "structure_name"), "hacim merkezli kübik");
    assert.equal(
      formatPropertyText("double hexagonal close-packed", "structure_name"),
      "çift hekzagonal sıkı paket",
    );
    assert.equal(
      formatPropertyText("triclinic, β-P4 (white phosphorus)", "structure_name"),
      "triklinik, β-P4 (beyaz fosfor)",
    );
    assert.equal(
      formatPropertyText("Temperature not stated in the source entry; hexagonal axes", "conditions"),
      "Kaynak sıcaklığı belirtmiyor; hekzagonal eksenler",
    );
    assert.equal(formatPropertyText("solid", "note"), "solid");
  });

  it("leaves no English in the translated fields of any element", () => {
    const texts = elements.flatMap((element) => [
      [element.crystallography.structure_name, "structure_name"],
      [element.crystallography.conditions, "conditions"],
      [element.thermodynamic_properties.density_g_cm3.conditions, "conditions"],
      [element.thermodynamic_properties.standard_state, "standard_state"],
      [element.history.discovery_reported, "discovery_reported"],
      [element.mechanical_properties.youngs_modulus_reported, "youngs_modulus_reported"],
      [element.mechanical_properties.shear_modulus_reported, "shear_modulus_reported"],
      ...element.isotopes.map((isotope) => [isotope.half_life, "half_life"]),
    ]);
    const left = texts
      .filter(([text]) => text)
      .map(([text, key]) => formatPropertyText(text, key))
      .filter((text) => ENGLISH.test(text) || /\d (y|d|h|min|s|ms)$/.test(text));
    assert.deepEqual([...new Set(left)], []);
  });

  it("shows the notes that belong to one record and leaves general ones to the section notes", () => {
    assert.deepEqual(recordNotes(bySymbol("Fe")), []);
    assert.match(recordNotes(bySymbol("C")).join(" "), /grafit içindir/);
    assert.match(recordNotes(bySymbol("N")).join(" "), /bir mol N₂ molekülü/);
    assert.deepEqual(recordNotes({ provenance: null }), []);
    // A note this page does not know yet is shown as written rather than hidden.
    assert.deepEqual(recordNotes({ provenance: { notes: ["Something new."] } }), ["Something new."]);
  });

  it("knows every note in the snapshot", () => {
    const english = [...elements, ...compounds].flatMap(recordNotes).filter((note) => ENGLISH.test(note));
    assert.deepEqual([...new Set(english)], []);
  });

  it("says in Turkish what a compound record lacks, and that an empty hazard list is not proof of safety", () => {
    const missing = "No usable value in PubChem: melting point, GHS classification.";
    assert.deepEqual(recordNotes({ provenance: { notes: [missing] } }), [
      "PubChem’de kullanılabilir değer yok: erime noktası, GHS sınıflandırması.",
    ]);
    const withheld =
      "Left out, because the licence of the source excludes commercial use: melting point (DrugBank); dissociation constants (DrugBank).";
    assert.deepEqual(recordNotes({ provenance: { notes: [withheld] } }), [
      "Kaynağının lisansı ticari kullanıma izin vermediği için alınmadı: erime noktası (DrugBank); ayrışma sabitleri (DrugBank).",
    ]);
    for (const { slug, safety } of compounds) {
      assert.match(formatPropertyText(safety.ghs.note, "note"), /^Boş liste.* güvenli olduğunu göstermez/, slug);
    }
  });

  it("names every licence in Turkish and leaves copyright lines as they are", () => {
    const credits = [...elements, ...compounds].flatMap(({ provenance }) => [...provenance.sources, ...(provenance.quoted_sources ?? [])]);
    const licenses = [...new Set(credits.map((credit) => credit.license))];
    assert.deepEqual(licenses.filter((license) => !/^(CC|MIT\b)/.test(license) && licenseLabel(license) === license), []);
    assert.equal(licenseLabel("CC BY 4.0"), "CC BY 4.0");
  });

  it("lists each hazard code once: the codes marked for API clients are the same ones again", () => {
    const so3 = compounds.find(({ slug }) => slug === "so3");
    const safety = propertySections(so3, true).find(({ key }) => key === "safety").value;
    assert.deepEqual(safety.ghs.hazard_codes, so3.safety.ghs.hazard_codes);
    assert.equal("non_commercial" in safety.ghs, false);
    const { non_commercial: marked, ...ghs } = so3.safety.ghs;
    assert.ok(marked.hazard_codes.length);
    assert.equal(sectionCount(safety), sectionCount({ ...so3.safety, ghs }));
  });

  it("has a Turkish label for every field of a compound", () => {
    const sections = ["identifiers", "molecular_properties", "physical_properties", "safety", "bioactivity_and_pharmacology"];
    const keys = new Set();
    const collect = (value) => {
      if (Array.isArray(value)) value.forEach(collect);
      else if (value && typeof value === "object")
        for (const [key, child] of Object.entries(value)) {
          keys.add(key);
          collect(child);
        }
    };
    for (const compound of compounds) {
      const shown = propertySections(compound, true).filter(({ key }) => sections.includes(key));
      assert.equal(shown.length, sections.length);
      shown.forEach(({ value }) => collect(value));
    }
    // An unknown key falls back to itself with spaces.
    assert.deepEqual([...keys].filter((key) => propertyLabel(key) === key.replace(/_/g, " ")), []);
  });
});
