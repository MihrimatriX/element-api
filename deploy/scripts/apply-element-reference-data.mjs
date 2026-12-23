/**
 * Fills empty slots of the element snapshot (science-service/Data/scientific-elements.json) with the
 * openly licensed values in deploy/data/element-reference-data.json and applies the listed corrections.
 * A slot that already has a different value is kept and reported. Running it twice changes nothing.
 *
 * Offline. refresh-scientific-catalog.mjs calls applyReferenceData() before it writes the snapshot.
 * Run: node deploy/scripts/apply-element-reference-data.mjs
 */
import { readFile, writeFile } from 'node:fs/promises';
import { pathToFileURL } from 'node:url';
import { licensed, root } from './science-sources.mjs';

const snapshotUrl = new URL('science-service/Data/scientific-elements.json', root);
const reference = JSON.parse(await readFile(new URL('deploy/data/element-reference-data.json', root), 'utf8'));

const ISOTOPE_FIELDS = ['half_life', 'spin_parity', 'decay_mode'];

const same = (a, b) => JSON.stringify(a) === JSON.stringify(b);
const parentOf = (record, path) => {
  const keys = path.split('.');
  const last = keys.pop();
  const parent = keys.reduce((node, key) => node?.[key], record);
  if (!parent || !(last in parent)) throw new Error(`${record.symbol}: no field ${path}`);
  return [parent, last];
};
/** Every key path of a value, so that records can be compared by shape. */
const shape = (value, path = '') => value === null || typeof value !== 'object' ? []
  : Array.isArray(value) ? [...new Set(value.flatMap(item => shape(item, `${path}[]`)))]
    : Object.entries(value).flatMap(([key, child]) => [`${path}.${key}`, ...shape(child, `${path}.${key}`)]);

/** Fills and corrects `elements` in place; throws when the input or the result is not plausible. */
export function applyReferenceData(elements) {
  const bySymbol = new Map(elements.map(element => [element.symbol, element]));
  if (elements.length !== 118 || bySymbol.size !== 118) throw new Error('Expected 118 different elements.');
  const find = symbol => bySymbol.get(symbol) ?? (() => { throw new Error(`Unknown element ${symbol}`); })();
  const kept = [];
  let filled = 0;
  /** symbol -> source id -> field paths supplied by that source */
  const supplied = new Map(elements.map(element => [element.symbol, new Map()]));
  const credit = (symbol, source, path) => {
    const sources = supplied.get(symbol);
    sources.set(source, [...new Set([...(sources.get(source) ?? []), path])]);
  };
  /** Writes a value into an empty slot; true when the slot now holds it. */
  const fill = (symbol, holder, key, value, path) => {
    if (holder[key] === null) {
      holder[key] = value;
      filled++;
    }
    if (same(holder[key], value)) return true;
    kept.push(`${symbol} ${path}: kept ${JSON.stringify(holder[key])}, reference ${JSON.stringify(value)}`);
    return false;
  };

  for (const element of elements) element.provenance.notes = [...(reference.notes[element.symbol] ?? [])];

  for (const { symbol, path, from, to, source } of reference.corrections) {
    const [holder, key] = parentOf(find(symbol), path);
    if (!same(holder[key], from) && !same(holder[key], to)) {
      throw new Error(`${symbol} ${path} is ${holder[key]}, neither the known error nor the correction; review the entry.`);
    }
    holder[key] = to;
    credit(symbol, source, path);
  }

  for (const { path, source, range, conversion, note, values } of reference.fields) {
    for (const [symbol, value] of Object.entries(values)) {
      if (typeof value === 'number' && !(value >= range?.[0] && value <= range?.[1])) throw new Error(`${symbol} ${path} = ${value} is outside ${range}`);
      const element = find(symbol);
      if (!fill(symbol, ...parentOf(element, path), value, path)) continue;
      credit(symbol, source, path);
      const { conversions, notes } = element.provenance;
      if (conversion && !conversions.includes(conversion)) conversions.push(conversion);
      if (note && !notes.includes(note)) notes.push(note);
    }
  }

  for (const [symbol, isotopes] of Object.entries(reference.isotopes)) {
    for (const [massNumber, values] of Object.entries(isotopes)) {
      const isotope = find(symbol).isotopes.find(item => item.mass_number === +massNumber);
      if (!isotope) throw new Error(`${symbol}-${massNumber} is not in the snapshot`);
      ISOTOPE_FIELDS.forEach((field, i) => {
        if (values[i] !== null && fill(symbol, isotope, field, values[i], `isotopes.${field}`)) credit(symbol, 'mendeleev', `isotopes.${field}`);
      });
    }
    find(symbol).provenance.notes.push(reference.isotope_note);
  }

  for (const [symbol, crystal] of Object.entries(reference.crystallography)) {
    const { crystallography } = find(symbol);
    const [a, b, c, alpha, beta, gamma] = crystal.cell;
    if (![a, b, c].every(x => x > 200 && x < 3000) || ![alpha, beta, gamma].every(x => x > 20 && x < 130)) throw new Error(`${symbol}: implausible unit cell`);
    const values = {
      structure_name: crystal.name,
      space_group_number: crystal.group,
      space_group_symbol: crystal.symbol,
      lattice_parameters_pm: { a, b, c, alpha, beta, gamma },
      conditions: crystal.conditions
    };
    // One measured structure is taken as a whole, never mixed with values from another source.
    const empty = Object.values({ ...crystallography, ...crystallography.lattice_parameters_pm, lattice_parameters_pm: null }).every(value => value === null);
    if (empty) {
      Object.assign(crystallography, values);
      filled += 11;
    }
    if (same(crystallography, values)) credit(symbol, 'cod', 'crystallography');
    else kept.push(`${symbol} crystallography: kept, reference COD ${crystal.cod}`);
  }

  for (const element of elements) {
    const { provenance, symbol } = element;
    const added = [...supplied.get(symbol)].map(([id, fields]) => {
      const { name, url } = reference.sources[id];
      const crystal = reference.crystallography[symbol];
      return {
        id,
        name: id === 'cod' ? `${name} — ${crystal.reference}` : name,
        url: id === 'cod' ? `${url}${crystal.cod}.html` : id === 'wikidata' ? `${url}wiki/${reference.wikidata_items[symbol]}` : url,
        retrieved_at: reference.retrieved_at,
        fields
      };
    });
    const claimed = new Set(added.flatMap(source => source.fields));
    provenance.sources = [
      ...provenance.sources.filter(source => !(source.id in reference.sources))
        .map(source => ({ ...source, fields: source.fields.filter(field => !claimed.has(field)) })),
      ...added
    ].map(licensed);
    provenance.retrieved_at = provenance.sources.map(source => source.retrieved_at).sort().at(-1);
  }

  const sections = ({ editorial, media, external_links, ...record }) => shape(record).join();
  const drifted = elements.filter(element => sections(element) !== sections(elements[0])).map(element => element.symbol);
  if (drifted.length) throw new Error(`Different keys than ${elements[0].symbol}: ${drifted.join(', ')}`);
  return { filled, kept };
}

if (import.meta.url === pathToFileURL(process.argv[1]).href) {
  const elements = JSON.parse(await readFile(snapshotUrl, 'utf8'));
  const { filled, kept } = applyReferenceData(elements);
  await writeFile(snapshotUrl, JSON.stringify(elements, null, 2) + '\n');
  console.log(`Filled ${filled} empty values in ${elements.length} elements.`);
  if (kept.length) console.warn(`Kept ${kept.length} existing values:\n${kept.join('\n')}`);
}
