/**
 * Builds the compound records of scientific-compounds.json from PubChem: one full record for every compound in
 * web-app/src/data/known-compounds.json (slug, names, formula and CID are ours, the rest is PubChem's).
 * Called by refresh-scientific-catalog.mjs. The rules that decide what may be taken are the exported functions.
 *
 * PubChem files the statements of many depositors under one CID, some of them about another substance (sodium chloride
 * carries the EU classification of an azo dye). A statement is used only when its source names our compound; names no rule
 * recognises are reviewed by hand in deploy/data/pubchem-review.json, and a new one stops the refresh. Statements of the sources
 * that deploy/data/source-licenses.json lists as not_quoted are left out.
 */
import { readFile } from 'node:fs/promises';
import { credit, download, mayQuote, mayTakeGhsCodes, nonCommercial, number, root, retrieved, source } from './science-sources.mjs';
import { composition } from './refresh-atlas.mjs';

const readJson = async path => JSON.parse(await readFile(new URL(path, root), 'utf8'));
/**
 * Decisions made by hand, per slug: `same` and `other` are source names that are or are not the compound; `unused_fields` and
 * `unused_values` (quote: reason) are not taken from PubChem; `cas_cid` is the record that has the CAS number when ours does not; `note` is
 * published with the record.
 */
const review = await readJson('deploy/data/pubchem-review.json');

const REST = 'https://pubchem.ncbi.nlm.nih.gov/rest';
const DESCRIPTORS = 'MolecularFormula,IUPACName,InChI,InChIKey,CanonicalSMILES,IsomericSMILES,XLogP,ExactMass,MonoisotopicMass,TPSA,Complexity,Charge,HBondDonorCount,HBondAcceptorCount,RotatableBondCount';
const EXPERIMENTS = { melting_point: 'Melting Point', boiling_point: 'Boiling Point', density: 'Density', solubility: 'Solubility', dissociation_constants: 'Dissociation Constants' };
const MAX_REPORTS = 4;
const GHS = 'GHS Classification';

const GHS_NOTE = 'An empty list means that no hazard code was reported, not that the substance is safe. Codes of all cited sources are combined: '
  + 'they can differ by supplier, form, concentration and jurisdiction. Consult the cited source and the current product SDS.';

const unique = items => [...new Set(items)];
const tidy = text => text.replace(/\s+/g, ' ').trim();
/** A name reduced to what two sources write alike: one spelling, letters and digits only. */
const fold = name => name.toLowerCase().replaceAll('sulph', 'sulf').replaceAll('aluminium', 'aluminum').replaceAll('caesium', 'cesium').replace(/[^\p{L}\p{N}]/gu, '');
/** The substance a source speaks about, without the registry and edition notes PubChem adds to it. */
const plainName = name => tidy(name.replace(/ \(EC: [^)]*\)$| - FY\d{4} \(.*$/, ''));
const atoms = parts => JSON.stringify([...parts].sort((a, b) => a.symbol.localeCompare(b.symbol)));
/** The atoms of a formula in one order, or null when the text is not a formula. */
const atomsOf = formula => {
  try {
    return atoms(composition(formula));
  } catch {
    return null;
  }
};

/** Isotope-labelled samples: the same formula, another substance. */
const LABELLED = /\d\dC\d?\b|-d\d\b|,d\d\b|-1[78]O|15N|carbon-1[34]|deuter|labell?ed/i;
/** Solutions, hydrates and technical mixtures: their melting point or density is not that of the compound. */
const MIXTURE = /solution|soln|aqueous|in water|\d ?%|fuming|spent|natural gas|(?<!an)hydrate/i;
/** Words that say how a sample was handled, not which substance it is. */
const QUALIFIER = /\b(anhydrous|solid|dust|fume|respirable|crude|stabilized|liquefied|obsolete|cryogenic liquid|refrigerated liquid|as [A-Z][a-z]?)\b|&/gi;
/** Texts that stand where a value should be. */
const PLACEHOLDER = /\[Table#|^for more |^(n\/?a|none|unknown|not (available|applicable|determined|established|pertinent|reported)|no data.*|-+|\?)\.?$/i;
/** The same heading also collects other quantities, other substances and remarks: a report must look like `is` and not like `not`. */
const TEMPERATURE = {
  is: /\d ?(°|º|deg)|^[^\d]*(decompos|sublime)[^\d]*(\([A-Z]+, \d{4}\))?$/i,
  not: new RegExp(`${MIXTURE.source}|\\bHCl\\b|iodide/|^[^;]*\\bheat\\b|constant|pH of|air = 1|@ 0\\.00`, 'i'),
  maxLength: 120
};
const RULES = {
  'Melting Point': TEMPERATURE,
  'Boiling Point': TEMPERATURE,
  Density: { is: /\d/, not: new RegExp(`${MIXTURE.source}|bulk|heat|enthalpy|critical|saturated|sea water|expansion|specific volume|vapou?r|thermal|: *$`, 'i'), maxLength: 160 },
  Solubility: { is: /./, not: /hydrate\//i, maxLength: 400 },
  'Dissociation Constants': { is: /\d/, not: /^$/, maxLength: 160 },
  'Non-Human Toxicity Values': { is: /\d/, not: /^$/, maxLength: 400 }
};

/** True for a CAS Registry Number with a correct check digit. */
export function isCasNumber(text) {
  if (!/^\d{2,7}-\d\d-\d$/.test(text)) return false;
  const digits = [...text.replaceAll('-', '')].map(Number);
  const check = digits.pop();
  return digits.reverse().reduce((sum, digit, i) => sum + digit * (i + 1), 0) % 10 === check;
}

/** One PubChem record (PUG View), read by section heading and limited to what its sources say about `compound`. */
export class PubChemRecord {
  constructor(record, compound) {
    this.url = `https://pubchem.ncbi.nlm.nih.gov/compound/${record.RecordNumber}`;
    this.compound = compound;
    this.atoms = atomsOf(compound.formula);
    this.reviewed = { same: [], other: [], unused_values: {}, ...review[compound.slug] };
    this.references = new Map((record.Reference ?? []).map(reference => [reference.ReferenceNumber, reference]));
    this.sections = new Map();
    const walk = items => {
      for (const { TOCHeading, Information, Section } of items ?? []) {
        this.sections.set(TOCHeading, [...(this.sections.get(TOCHeading) ?? []), ...(Information ?? [])]);
        walk(Section);
      }
    };
    walk(record.Section);
    this.title = record.RecordTitle;
    this.names = new Set([this.title, ...['IUPAC Name', 'Depositor-Supplied Synonyms', 'MeSH Entry Terms']
      .flatMap(heading => this.#section(heading)).flatMap(PubChemRecord.texts)].map(fold));
    /** False when PubChem does not use our name for this CID: the CID may be another substance. */
    this.knowsOurName = this.names.has(fold(compound.names.en)) || this.reviewed.same.includes(this.title);
    this.names.add(fold(compound.names.en));
    this.unreviewed = new Set();
    /** Heading -> sources that have something on it which their licence keeps us from quoting. */
    this.withheld = new Map();
  }

  static texts(info) {
    const { StringWithMarkup, Number: numbers, Unit } = info.Value;
    // A number without a unit (some DrugBank temperatures) says nothing.
    return (StringWithMarkup?.map(part => part.String ?? '') ?? (Unit ? numbers.map(n => `${n} ${Unit}`) : [])).map(tidy).filter(Boolean);
  }

  #section(heading) {
    return this.sections.get(heading) ?? [];
  }

  /** True when the source of `info` speaks about this compound. Remembers names that no rule and no review covers. */
  #isAboutCompound(info) {
    const name = this.#nameIn(info);
    if (LABELLED.test(name) || this.reviewed.other.includes(name)) return false;
    // "Tin(II) chloride (SnCl2)" and "phenol; carbolic acid": several names, all of them ours.
    const isName = text => {
      if (this.names.has(fold(text.replace(QUALIFIER, ''))) || atomsOf(text) === this.atoms) return true;
      const [, first, second] = text.match(/^(.*?) ?[([](.+)[)\]]$/) ?? [];
      return Boolean(second) && (!first || isName(first)) && isName(second);
    };
    if (this.reviewed.same.includes(name) || name.split('; ').every(isName)) return true;
    this.unreviewed.add(name);
    return false;
  }

  #nameIn(info) {
    return plainName(this.references.get(info.ReferenceNumber)?.Name ?? '');
  }

  /** The statements under a heading that are about this compound; `pure` leaves out those about its solutions and mixtures. */
  statements(heading, { pure = false } = {}) {
    return this.#section(heading).filter(info => !(pure && MIXTURE.test(this.#nameIn(info))) && this.#isAboutCompound(info));
  }

  /** The same statements without those of the sources we must not quote. */
  quotable(heading, options) {
    return this.statements(heading, options).filter(info => this.#mayQuote(this.#sourceOf(info, heading), heading));
  }

  #mayQuote({ source: name }, heading) {
    if (heading === GHS ? mayTakeGhsCodes(name) : mayQuote(name)) return true;
    this.withheld.set(heading, unique([...(this.withheld.get(heading) ?? []), name]));
    return false;
  }

  #sourceOf(info, heading) {
    const reference = this.references.get(info.ReferenceNumber);
    return { source: reference?.SourceName ?? 'PubChem', source_url: info.URL ?? reference?.URL ?? `${this.url}#section=${encodeURIComponent(heading)}` };
  }

  /** Quoted measurements of the compound itself: at most two per statement and four in all, each with its own source link. */
  reports(heading) {
    const { is, not, maxLength } = RULES[heading];
    const usable = value => value.length <= maxLength && is.test(value) && !not.test(value) && !PLACEHOLDER.test(value) && !(value in this.reviewed.unused_values);
    const quotes = this.statements(heading, { pure: true }).flatMap(info => PubChemRecord.texts(info).filter(usable).slice(0, 2)
      // "3.47" under the label "Acidic pKa"
      .map(value => ({ value: info.Name && /^\W?\d/.test(value) ? `${info.Name}: ${value}` : value, ...this.#sourceOf(info, heading) })))
      .filter(quote => this.#mayQuote(quote, heading));
    const distinct = [...new Map(quotes.toReversed().map(quote => [quote.value.toLowerCase(), quote])).values()].toReversed();
    // Numbers in SI units first; the PAC database last, because it repeats other sources without units.
    const rank = ({ value, source }) => (source.startsWith('PAC ') ? 2 : 0) + (value.includes('°F') || !/\d/.test(value) ? 1 : 0);
    return distinct.sort((a, b) => rank(a) - rank(b)).slice(0, MAX_REPORTS);
  }

  /** The sources of a section, once per URL. */
  sourcesOf(heading, max = MAX_REPORTS, statements = this.statements(heading)) {
    const links = statements.map(info => this.#sourceOf(info, heading));
    return [...new Map(links.map(link => [link.source_url, link])).values()].slice(0, max);
  }

  /**
   * The compound's own CAS number, or an empty list. PubChem also lists forms, minerals, isotopes and mistakes, so the
   * number most sources give wins; sources that use our name or our formula, as in "Iron oxide (Fe3O4)", count first.
   */
  cas() {
    const own = new Set([this.compound.names.en, this.title].map(fold));
    const namesUs = name => own.has(fold(name)) || atomsOf(name.match(/\(([A-Z][A-Za-z\d()]*)\)$/)?.[1] ?? '') === this.atoms;
    const votes = new Map();
    for (const info of this.#section('CAS')) {
      const reference = this.references.get(info.ReferenceNumber);
      for (const text of PubChemRecord.texts(info).filter(isCasNumber)) {
        const vote = votes.get(text) ?? votes.set(text, { named: new Set(), all: new Set() }).get(text);
        vote.all.add(reference.SourceName);
        if (namesUs(this.#nameIn(info))) vote.named.add(reference.SourceName);
      }
    }
    const [first, second] = [...votes].sort(([, a], [, b]) => b.named.size - a.named.size || b.all.size - a.all.size);
    const tie = second && first[1].named.size === second[1].named.size && first[1].all.size === second[1].all.size;
    return first && !tie ? [first[0]] : [];
  }

  /** Every code, signal word and pictogram that a source reports for the compound (policy: union, never a choice between sources). */
  ghs() {
    const statements = this.quotable(GHS);
    const reported = infos => {
      const texts = name => infos.filter(info => info.Name === name).flatMap(PubChemRecord.texts);
      return {
        // "H300+H310 (11.2%): Fatal if swallowed": the codes stand before the colon.
        hazard_codes: unique(texts('GHS Hazard Statements').flatMap(text => text.split(':')[0].match(/\bH\d{3}[A-Za-z]{0,2}\b/g) ?? [])),
        precautionary_codes: unique(texts('Precautionary Statement Codes').flatMap(text => text.match(/\bP\d{3}\b/g) ?? [])),
        signal_words: unique(texts('Signal')),
        pictograms: unique(infos.flatMap(info => info.Value?.StringWithMarkup ?? []).flatMap(part => part.Markup ?? [])
          .map(markup => markup.URL?.match(/GHS\d{2}/)?.[0]).filter(Boolean))
      };
    };
    const all = reported(statements);
    const free = reported(statements.filter(info => !nonCommercial(this.#sourceOf(info, GHS).source)));
    return {
      ...all,
      /** What only sources with a non-commercial licence report. */
      non_commercial: Object.fromEntries(Object.entries(all).map(([list, items]) => [list, items.filter(item => !free[list].includes(item))])),
      sources: this.sourcesOf(GHS, Infinity, statements),
      note: GHS_NOTE
    };
  }

  /** NFPA 704 ratings, each only when all sources agree. The special notice is left out: PubChem's shows "no water" for ethylene. */
  nfpa() {
    const statements = this.quotable('NFPA Hazard Classification', { pure: true });
    const rating = name => {
      const values = unique(statements.filter(info => info.Name === name).flatMap(PubChemRecord.texts).map(text => number(text.match(/^([0-4]) - /)?.[1])));
      return values.length === 1 ? values[0] : null;
    };
    return {
      health: rating('NFPA Health Rating'),
      flammability: rating('NFPA Fire Rating'),
      instability: rating('NFPA Instability Rating'),
      special: null,
      sources: this.sourcesOf('NFPA Hazard Classification', MAX_REPORTS, statements)
    };
  }

  /** OSHA's 8-hour limit in mg/m³, only when it is one number for the compound (not a ceiling, not a dust fraction). */
  oshaLimit() {
    const statements = this.statements('Permissible Exposure Limit (PEL)', { pure: true })
      .filter(info => /\(OSHA\)$/.test(this.references.get(info.ReferenceNumber)?.SourceName) && info.Name?.startsWith('PEL-TWA'));
    const values = unique(statements.flatMap(PubChemRecord.texts).map(text => number(text.match(/^(?:[\d.]+ ppm \()?([\d.]+) ?mg\/m³\)?$/)?.[1])));
    const limit = values.length === 1 ? values[0] : null;
    return { limit, sources: limit === null ? [] : this.sourcesOf('Permissible Exposure Limit (PEL)', MAX_REPORTS, statements) };
  }
}

/** Dot paths of the filled fields, for provenance: a field PubChem did not supply is not credited to it. */
const holdsData = value => value !== null && (typeof value !== 'object' || Object.values(value).some(holdsData));
function filled(record, paths) {
  return paths.filter(path => holdsData(path.split('.').reduce((node, key) => node[key], record)));
}

/** The sources whose statements are in the record. The links to mechanism, metabolism and half-life carry no text and need no licence. */
const citations = node => Object.entries(node ?? {}).flatMap(([key, value]) => (key === 'source' ? [value] : typeof value === 'object' ? citations(value) : []));
const quotedSources = record => unique(citations([record.physical_properties, record.safety]));

/** What a reader has to know about this record: what PubChem does not have, and what was left out on purpose. */
function notes(record, view) {
  const { ghs } = record.safety;
  const missing = [
    ['CAS number', 'CAS', record.identifiers.cas],
    ...Object.entries(EXPERIMENTS).map(([key, heading]) => [key.replace('_', ' '), heading, record.physical_properties[key]]),
    ['GHS classification', GHS, ghs.sources]
  ].filter(([, , found]) => !found.length);
  // Most compounds have no dissociation constant to report.
  const absent = missing.filter(([name, heading]) => !view.withheld.has(heading) && name !== 'dissociation constants').map(([name]) => name);
  const withheld = missing.filter(([, heading]) => view.withheld.has(heading)).map(([name, heading]) => `${name} (${view.withheld.get(heading).join(', ')})`);
  return [
    ...(view.reviewed.note ? [view.reviewed.note] : []),
    ...(absent.length ? [`No usable value in PubChem: ${absent.join(', ')}.`] : []),
    ...(withheld.length ? [`Left out, because the licence of the source excludes commercial use: ${withheld.join('; ')}.`] : []),
    ...(ghs.sources.length && !ghs.hazard_codes.length ? ['GHS: the cited sources report "Not Classified", which is not proof of safety.'] : [])
  ];
}

/**
 * One snapshot record. `descriptors` is the row of the property request, `view` the PubChemRecord, `masses` symbol -> atomic mass,
 * `casView` the record that has the CAS number.
 */
export function compoundRecord(compound, descriptors, view, masses, casView = view) {
  if (atomsOf(descriptors.MolecularFormula) !== view.atoms) {
    throw new Error(`${compound.slug}: CID ${compound.cid} is ${view.title} (${descriptors.MolecularFormula}), not ${compound.formula}. Correct the CID in known-compounds.json.`);
  }
  if (!view.knowsOurName) {
    throw new Error(`${compound.slug}: PubChem does not call CID ${compound.cid} (${view.title}) "${compound.names.en}". Check it, then add its title to "same" in deploy/data/pubchem-review.json.`);
  }
  const osha = view.oshaLimit();
  const record = {
    id: compound.slug,
    slug: compound.slug,
    names: { ...compound.names, iupac: descriptors.IUPACName ?? null },
    identifiers: {
      pubchem_cid: compound.cid,
      cas: casView.cas(),
      inchi: descriptors.InChI ?? null,
      inchi_key: descriptors.InChIKey ?? null,
      smiles: descriptors.SMILES ?? null,
      connectivity_smiles: descriptors.ConnectivitySMILES ?? null
    },
    molecular_properties: {
      molecular_formula: descriptors.MolecularFormula,
      // PubChem rounds the same sum to whole numbers for lead and to 0.1 for lithium compounds.
      molecular_weight_g_mol: Number(composition(compound.formula).reduce((sum, { symbol, count }) => sum + masses.get(symbol) * count, 0).toFixed(3)),
      exact_mass_da: number(descriptors.ExactMass),
      monoisotopic_mass_da: number(descriptors.MonoisotopicMass),
      formal_charge: descriptors.Charge ?? null,
      xlogp: descriptors.XLogP ?? null,
      topological_polar_surface_area_a2: descriptors.TPSA ?? null,
      hydrogen_bond_donors: descriptors.HBondDonorCount ?? null,
      hydrogen_bond_acceptors: descriptors.HBondAcceptorCount ?? null,
      rotatable_bonds: descriptors.RotatableBondCount ?? null,
      complexity: descriptors.Complexity ?? null
    },
    physical_properties: Object.fromEntries(Object.entries(EXPERIMENTS).map(([key, heading]) => [key, view.reports(heading)])),
    safety: {
      ghs: view.ghs(),
      nfpa_704: view.nfpa(),
      toxicology: {
        ld50_oral_rat_mg_kg: null,
        ld50_oral_mouse_mg_kg: null,
        reported_values: view.reports('Non-Human Toxicity Values'),
        occupational_exposure_limits: { osha_pel_mg_m3: osha.limit, acgih_tlv_mg_m3: null, sources: osha.sources },
        sources: view.sourcesOf('Non-Human Toxicity Values', MAX_REPORTS, view.quotable('Non-Human Toxicity Values'))
      }
    },
    bioactivity_and_pharmacology: {
      target_proteins: null,
      mechanism_of_action: null,
      metabolism: null,
      elimination_half_life_hours: null,
      mechanism_sources: view.sourcesOf('Mechanism of Action'),
      metabolism_sources: view.sourcesOf('Metabolism/Metabolites'),
      half_life_sources: view.sourcesOf('Biological Half-Life')
    }
  };

  for (const path of view.reviewed.unused_fields ?? []) {
    const [section, key] = path.split('.');
    if (!(key in record[section])) throw new Error(`pubchem-review.json: ${compound.slug} has no ${path}`);
    record[section][key] = null;
  }

  record.provenance = {
    schema_version: '2.0',
    retrieved_at: retrieved,
    null_meaning: 'Not normalized or unavailable in this snapshot; not zero or evidence of safety.',
    sources: [source('pubchem', 'PubChem / NCBI', view.url, filled(record, [
      'names.iupac',
      ...Object.keys(record.identifiers).map(key => `identifiers.${key}`),
      ...Object.keys(record.molecular_properties).filter(key => key !== 'molecular_weight_g_mol').map(key => `molecular_properties.${key}`),
      ...Object.keys(record.physical_properties).map(key => `physical_properties.${key}`),
      'safety.ghs.hazard_codes', 'safety.ghs.precautionary_codes', 'safety.ghs.signal_words', 'safety.ghs.pictograms',
      'safety.nfpa_704', 'safety.toxicology.reported_values', 'safety.toxicology.occupational_exposure_limits.osha_pel_mg_m3',
      ...['mechanism', 'metabolism', 'half_life'].map(key => `bioactivity_and_pharmacology.${key}_sources`)
    ]))],
    quoted_sources: quotedSources(record).map(credit),
    conversions: ['Molar mass: sum of the atomic masses of /api/v2/elements, three decimals'],
    editorial_fields: ['names.tr', 'names.en', 'slug'],
    measurement_policy: 'Experimental reports retain their original units, conditions and source. Conflicting measurements are not collapsed into a single number. '
      + 'Changes to the quoted statements: white space is tidied, a label is put before a bare number ("Acidic pKa: 3.47"), at most four are kept, and GHS codes are taken out of the hazard statements. '
      + 'PubChem computes the IUPAC name and the structure descriptors for the structure it draws: for a salt, an oxide or another network solid that is one formula unit, not the solid.',
    notes: notes(record, view)
  };
  if (casView !== view) {
    record.provenance.sources[0].fields = record.provenance.sources[0].fields.filter(field => field !== 'identifiers.cas');
    record.provenance.sources.push(source('pubchem', 'PubChem / NCBI', casView.url, ['identifiers.cas']));
  }
  return record;
}

/** The example aspirin record has a concise editorial synthesis and its human targets, with the upstream evidence retained. */
async function completeAspirin({ bioactivity_and_pharmacology: pharmacology, provenance }) {
  if (!pharmacology.mechanism_sources.length || !pharmacology.metabolism_sources.length) throw new Error('Aspirin: the evidence behind the editorial text is gone.');
  pharmacology.mechanism_of_action = 'Siklooksijenaz enzimlerini asetilleyerek prostaglandin ve tromboksan sentezini geri dönüşsüz olarak inhibe eder.';
  pharmacology.metabolism = 'Esterazlarla salisilata hidrolize edilir; salisilatın sonraki metabolizması başlıca karaciğerde gerçekleşir.';
  provenance.editorial_fields.push('bioactivity_and_pharmacology.mechanism_of_action', 'bioactivity_and_pharmacology.metabolism');
  // Human COX-1 (P23219) and COX-2 (P35354), verified against UniProt before they are listed.
  pharmacology.target_proteins = [];
  for (const id of ['P23219', 'P35354']) {
    const protein = await download(`https://rest.uniprot.org/uniprotkb/${id}.json`, `uniprot-${id}.json`);
    if (protein.primaryAccession !== id || protein.organism?.taxonId !== 9606) throw new Error(`Unexpected human target ${id}`);
    const url = `https://www.uniprot.org/uniprotkb/${id}/entry`;
    pharmacology.target_proteins.push({ name: protein.proteinDescription.recommendedName.fullName.value, uniprot_id: id, action: 'irreversible inhibitor', source_url: url });
    provenance.sources.push(source('uniprot', 'UniProt — ' + id, url, ['bioactivity_and_pharmacology.target_proteins']));
  }
  provenance.quoted_sources.push(credit('UniProt'));
}

/** Downloads (or reads from the cache) everything the compound records need and returns them. Writes nothing. */
export async function buildCompounds() {
  const compounds = (await readJson('web-app/src/data/known-compounds.json'))
    .map(({ slug, formula, nameTr, nameEn, cid }) => ({ slug, formula, cid, names: { tr: nameTr, en: nameEn } }));
  const masses = new Map((await readJson('science-service/Data/scientific-elements.json')).map(element => [element.symbol, element.atomic_properties.atomic_mass]));
  const cids = unique(compounds.map(compound => compound.cid));

  // One batched request for the descriptors of all CIDs; a cached answer from before a CID was added is replaced.
  const request = options => download(`${REST}/pug/compound/cid/${cids.join(',')}/property/${DESCRIPTORS}/JSON`, 'compound-descriptors.json', options);
  const byCid = payload => new Map(payload.PropertyTable.Properties.map(row => [row.CID, row]));
  let descriptors = byCid(await request());
  if (cids.some(cid => !descriptors.has(cid))) descriptors = byCid(await request({ fresh: true }));

  const open = async (cid, compound) => new PubChemRecord((await download(`${REST}/pug_view/data/compound/${cid}/JSON`, `compound-${cid}.json`)).Record, compound);
  const records = [];
  const unreviewed = [];
  for (const compound of compounds) {
    const row = descriptors.get(compound.cid);
    if (!row) throw new Error(`No descriptor response for ${compound.slug} (CID ${compound.cid})`);
    const view = await open(compound.cid, compound);
    const casCid = view.reviewed.cas_cid;
    const record = compoundRecord(compound, row, view, masses, casCid && await open(casCid, compound));
    if (compound.slug === 'aspirin') await completeAspirin(record);
    record.provenance.retrieved_at = record.provenance.sources.map(entry => entry.retrieved_at).sort().at(-1);
    records.push(record);
    unreviewed.push(...[...view.unreviewed].map(name => `${compound.slug}: ${name}`));
    if (records.length % 50 === 0) console.log(`Compounds: ${records.length}/${compounds.length}`);
  }
  if (unreviewed.length) {
    throw new Error(`Sources with a name no rule recognises; put each into "same" or "other" of its compound in deploy/data/pubchem-review.json:\n${unreviewed.join('\n')}`);
  }
  return records;
}
