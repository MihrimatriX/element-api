/**
 * Rebuilds the versioned public scientific snapshots served by the v2 API:
 *   - scientific-compounds.json: a PubChem record for every compound of the atlas (pubchem-compounds.mjs)
 *   - scientific-elements.json:  118 elements from PubChem + RSC + NIST isotopes, completed and corrected
 *     from deploy/data/element-reference-data.json (apply-element-reference-data.mjs)
 * then re-applies the atlas layer (refresh-atlas.mjs). No external request happens on the API read path.
 *
 * Downloads are cached in artifacts/science-cache/ or in the folder SCIENCE_CACHE names; --force ignores the cache.
 * Run: node deploy/scripts/refresh-scientific-catalog.mjs [--compounds] [--force]
 *      --compounds leaves the element data as it is.
 */
import { readFile, writeFile } from 'node:fs/promises';
import { applyReferenceData } from './apply-element-reference-data.mjs';
import { buildCompounds } from './pubchem-compounds.mjs';
import { refreshAtlas } from './refresh-atlas.mjs';
import { download, mayQuote, number, retrieved, root, source } from './science-sources.mjs';

if (process.argv.includes('--compounds')) {
  await refreshAtlas(false, [], false, await buildCompounds());
  process.exit();
}

/** Rounds to 10 significant digits to hide floating-point noise from unit conversions. */
const rounded = n => Number(n.toPrecision(10));
/** eV per particle -> kJ/mol. */
const evToKj = value => number(value) == null ? null : rounded(number(value) * 96.4853321233);
/** Kelvin value -> { k, c } pair. */
const temperature = value => ({ k: number(value), c: number(value) == null ? null : rounded(number(value) - 273.15) });
/** Turns an HTML table cell into plain text (tags dropped, common entities decoded, whitespace collapsed). */
const clean = s => s
  .replace(/<[^>]*>/g, ' ')
  .replace(/&nbsp;/g, ' ')
  .replace(/&minus;|&#8722;/g, '-')
  .replace(/&gt;/g, '>')
  .replace(/&lt;/g, '<')
  .replace(/&[^;]+;/g, ' ')
  .replace(/\s+/g, ' ')
  .trim();

// ---------------------------------------------------------------------------------------------
// Elements
// ---------------------------------------------------------------------------------------------

// PubChem periodic table: columns and cell arrays arrive separately, zip them into one object per element.
const { Table: table } = await download('https://pubchem.ncbi.nlm.nih.gov/rest/pug/periodictable/JSON', 'periodic.json');
const rows = table.Row.map(row => Object.fromEntries(table.Columns.Column.map((key, i) => [key, row.Cell[i]])));
if (rows.length !== 118) throw new Error('Expected 118 PubChem elements.');

// Turkish names, categories and table positions come from the web app's compact element list.
const frontend = await readFile(new URL('web-app/src/services/elementData.ts', root), 'utf8');
const localized = new Map(frontend.match(/const rawElements = "([^"]+)"/)[1].split('|').map(row => {
  const [z, symbol, tr, category, rowIndex, col] = row.split(',');
  return [symbol, { z: +z, tr, category, row: +rowIndex, col: +col }];
}));

// NIST isotope compositions for every element, as one ASCII page.
const nistUrl = 'https://physics.nist.gov/cgi-bin/Compositions/stand_alone.pl?ele=&all=all&ascii=ascii2';
const nist = await download(nistUrl, 'isotopes.html', { json: false });
const isotopeRecords = [...nist.matchAll(/Atomic Number = (\d+)\r?\nAtomic Symbol = (\w+)\r?\nMass Number = (\d+)\r?\nRelative Atomic Mass = ([^\r\n]*)\r?\nIsotopic Composition = ([^\r\n]*)\r?\nStandard Atomic Weight = ([^\r\n]*)/g)];
if (isotopeRecords.length < 300) throw new Error('NIST isotope format changed.');

/** Expands noble-gas cores such as "[Ne] 3s2" into the full configuration, recursively. */
function expandConfiguration(config, seen = new Set()) {
  return config.replace(/\[([A-Za-z]+)\]/g, (_, symbol) => {
    if (seen.has(symbol)) throw new Error('Cyclic electron configuration');
    const inner = rows.find(r => r.Symbol === symbol)?.ElectronConfiguration;
    if (!inner) throw new Error(`Unknown electron core ${symbol}`);
    return expandConfiguration(inner, new Set([...seen, symbol])) + ' ';
  });
}

const elements = [];
for (const row of rows) {
  const loc = localized.get(row.Symbol);
  if (!loc || loc.z !== +row.AtomicNumber) throw new Error(`Missing layout for ${row.Symbol}`);

  // RSC element page: scraped as a flat list of table cells; a fact is the cell after its label, null when the page has none.
  const rscName = ({ Cs: 'caesium', Al: 'aluminium' })[row.Symbol] ?? row.Name.toLowerCase();
  const rscUrl = `https://periodic-table.rsc.org/element/${row.AtomicNumber}/${rscName}`;
  const html = await download(rscUrl, `rsc-${row.Symbol}.html`, { json: false });
  const cells = [...html.matchAll(/<tr\b[^>]*>([\s\S]*?)<\/tr>/gi)]
    .flatMap(tr => [...tr[1].matchAll(/<t[dh]\b[^>]*>([\s\S]*?)<\/t[dh]>/gi)].map(x => clean(x[1])));
  const fact = label => {
    const i = cells.findIndex(c => c.startsWith(label));
    return i < 0 || /^(unknown|-)?$/i.test(cells[i + 1]) ? null : cells[i + 1];
  };
  const strictFact = label => number(fact(label));
  // The text of a cell, "211.4 (soft); 152.3 (cast)", is a quote; the number alone is a fact.
  const quote = label => mayQuote('Royal Society of Chemistry') ? fact(label) : null;
  const energy = [...(fact('Ionisation energies') ?? '').matchAll(/\d+\s*(?:st|nd|rd|th)\s+([\d.]+)/g)].map(m => +m[1]);

  const isotopes = isotopeRecords.filter(m => +m[1] === +row.AtomicNumber).map(m => ({
    mass_number: +m[3],
    exact_mass_da: number(m[4].replace(/\(.*$/, '')),
    exact_mass_reported: m[4].trim(),
    abundance_percent: number(m[5].replace(/\(.*$/, '')) == null ? null : rounded(number(m[5].replace(/\(.*$/, '')) * 100),
    abundance_fraction_reported: m[5].trim() || null,
    half_life: null,
    spin_parity: null,
    decay_mode: null
  }));

  // Lanthanide/actinide rows (8, 9) are the f-block; otherwise the column decides the block.
  const block = loc.row > 7 ? 'f' : loc.col <= 2 || row.Symbol === 'He' ? 's' : loc.col >= 13 ? 'p' : 'd';
  // NIST standard atomic weight such as "55.845(2)": value plus uncertainty in the last digits.
  // NIST writes "&nbsp;" for elements without one.
  const weight = clean(isotopeRecords.find(m => +m[1] === +row.AtomicNumber)?.[6] ?? '') || null;
  const preciseMass = weight && /^\d+(\.\d+)?\(\d+\)$/.test(weight) ? number(weight.replace(/\(.*/, '')) : null;
  const uncertainty = preciseMass == null
    ? null
    : rounded(Number(weight.match(/\((\d+)\)/)[1]) * 10 ** -(weight.split('.')[1]?.split('(')[0].length ?? 0));
  // Electrons per shell from the expanded configuration; only trusted when the total equals Z.
  const fullConfiguration = expandConfiguration(row.ElectronConfiguration ?? '').match(/\d[spdf]\d+/g) ?? [];
  const shells = Array.from(
    { length: loc.row > 7 ? loc.row - 2 : loc.row },
    (_, i) => fullConfiguration.filter(c => +c[0] === i + 1).reduce((sum, c) => sum + +c.slice(2), 0)
  );
  const validConfiguration = shells.reduce((sum, n) => sum + n, 0) === +row.AtomicNumber;

  elements.push({
    id: `${row.Symbol.toLowerCase()}-${row.AtomicNumber}`,
    atomic_number: +row.AtomicNumber,
    symbol: row.Symbol,
    names: { tr: loc.tr, en: row.Name, la: row.Symbol === 'Fe' ? 'Ferrum' : null, de: row.Symbol === 'Fe' ? 'Eisen' : null },
    classification: {
      period: loc.row > 7 ? loc.row - 2 : loc.row,
      group: loc.row > 7 ? null : loc.col,
      block,
      series: row.GroupBlock,
      category: loc.category,
      cas_number: /^\d+-\d+-\d$/.test(fact('CAS number')) ? fact('CAS number') : null,
      appearance: null
    },
    layout: { row: loc.row, column: loc.col },
    atomic_properties: {
      // PubChem renamed the AtomicMass column to AtomicWeight in 2026.
      atomic_mass: preciseMass ?? number(row.AtomicWeight ?? row.AtomicMass),
      standard_atomic_weight_reported: weight,
      standard_atomic_weight_uncertainty: uncertainty,
      electron_configuration: { short: row.ElectronConfiguration || null, full: validConfiguration ? fullConfiguration.join(' ') : null },
      term_symbol: null,
      electrons_per_shell: validConfiguration ? shells : null,
      valence_electrons: null,
      oxidation_states: { common: row.OxidationStates ? row.OxidationStates.split(',').map(s => number(s.trim())) : null, rare: null },
      electronegativity: { pauling: number(row.Electronegativity), allen: null, allred_rochow: null, mulliken: null },
      ionization_energies_kj_mol: energy.length ? energy : number(row.IonizationEnergy) == null ? null : [evToKj(row.IonizationEnergy)],
      electron_affinity_kj_mol: evToKj(row.ElectronAffinity),
      radii_pm: {
        atomic_empirical: null,
        atomic_calculated: null,
        covalent_single_bond: strictFact('Covalent radius') == null ? null : rounded(strictFact('Covalent radius') * 100),
        covalent_double_bond: null,
        covalent_triple_bond: null,
        van_der_waals: number(row.AtomicRadius)
      }
    },
    thermodynamic_properties: {
      standard_state: row.StandardState?.toLowerCase() || null,
      melting_point: temperature(row.MeltingPoint),
      boiling_point: temperature(row.BoilingPoint),
      triple_point: { temperature_k: null, pressure_kpa: null },
      critical_point: { temperature_k: null, pressure_mpa: null },
      density_g_cm3: { reported: number(row.Density), conditions: 'PubChem periodic-table reference conditions; not asserted to be STP.', stp: null, liquid_at_mp: null },
      enthalpy_of_fusion_kj_mol: null,
      enthalpy_of_vaporization_kj_mol: null,
      specific_heat_capacity_j_g_k: strictFact('Specific heat capacity') == null ? null : rounded(strictFact('Specific heat capacity') / 1000),
      molar_heat_capacity_j_mol_k: null
    },
    mechanical_properties: {
      mohs_hardness: null,
      vickers_hardness_mpa: null,
      brinell_hardness_mpa: null,
      youngs_modulus_gpa: strictFact("Young's modulus"),
      youngs_modulus_reported: quote("Young's modulus"),
      shear_modulus_gpa: strictFact('Shear modulus'),
      shear_modulus_reported: quote('Shear modulus'),
      bulk_modulus_gpa: strictFact('Bulk modulus'),
      poissons_ratio: null,
      speed_of_sound_m_s: null
    },
    electromagnetic_and_optical: {
      electrical_resistivity_ohm_m: null,
      electrical_conductivity_s_m: null,
      thermal_conductivity_w_m_k: null,
      thermal_expansion_coefficient_um_m_k: null,
      magnetic_ordering: null,
      curie_temperature_k: null,
      refractive_index: null
    },
    crystallography: {
      structure_name: null,
      space_group_number: null,
      space_group_symbol: null,
      lattice_parameters_pm: { a: null, b: null, c: null, alpha: null, beta: null, gamma: null },
      conditions: null
    },
    abundance: { universe_mass_percent: null, solar_system_mass_percent: null, crust_mg_kg: null, ocean_mg_l: null, human_body_mass_percent: null },
    history: {
      discovered_year: /^\d+$/.test(row.YearDiscovered) ? +row.YearDiscovered : null,
      discovery_reported: row.YearDiscovered || null,
      discoverers: null,
      etymology: null
    },
    isotopes,
    provenance: {
      schema_version: '2.0',
      retrieved_at: retrieved,
      null_meaning: 'Not available in this snapshot; not zero or evidence of absence.',
      isotope_scope: 'NIST reference isotope compositions; not an exhaustive radioactive isotope catalogue. Stability is not inferred from natural abundance.',
      sources: [
        source('pubchem', 'PubChem / NCBI', 'https://pubchem.ncbi.nlm.nih.gov/periodic-table/', [
          'names.en',
          ...(preciseMass == null ? ['atomic_properties.atomic_mass'] : []),
          'atomic_properties.electron_configuration.short',
          'atomic_properties.electronegativity.pauling',
          'atomic_properties.oxidation_states.common',
          'atomic_properties.electron_affinity_kj_mol',
          'atomic_properties.radii_pm.van_der_waals',
          'thermodynamic_properties.standard_state',
          'thermodynamic_properties.melting_point',
          'thermodynamic_properties.boiling_point',
          'thermodynamic_properties.density_g_cm3.reported',
          'history.discovered_year',
          'history.discovery_reported'
        ]),
        source('rsc', 'Royal Society of Chemistry', rscUrl, [
          'classification.cas_number',
          'atomic_properties.radii_pm.covalent_single_bond',
          ...(energy.length ? ['atomic_properties.ionization_energies_kj_mol'] : []),
          'thermodynamic_properties.specific_heat_capacity_j_g_k',
          'mechanical_properties.youngs_modulus_gpa',
          'mechanical_properties.shear_modulus_gpa',
          ...(mayQuote('Royal Society of Chemistry') ? ['mechanical_properties.youngs_modulus_reported', 'mechanical_properties.shear_modulus_reported'] : []),
          'mechanical_properties.bulk_modulus_gpa'
        ]),
        source('nist', 'NIST — isotope compositions', `https://physics.nist.gov/cgi-bin/Compositions/stand_alone.pl?ele=${row.Symbol}`, [
          'isotopes.mass_number',
          'isotopes.exact_mass_da',
          'isotopes.exact_mass_reported',
          'isotopes.abundance_percent',
          'isotopes.abundance_fraction_reported',
          ...(weight == null ? [] : ['atomic_properties.standard_atomic_weight_reported']),
          ...(preciseMass == null ? [] : ['atomic_properties.atomic_mass', 'atomic_properties.standard_atomic_weight_uncertainty'])
        ])
      ],
      conversions: [
        'eV per particle × 96.4853321233 = kJ/mol',
        '°C = K − 273.15',
        'Å × 100 = pm',
        'J/(kg K) ÷ 1000 = J/(g K)',
        'Full electron configuration and shell populations: expanded PubChem noble-gas core; total electrons validated against atomic number'
      ],
      editorial_fields: ['names.tr', 'names.la', 'names.de', 'classification.category', 'layout'],
      notes: []
    }
  });
  if (elements.length % 20 === 0) console.log(`Elements: ${elements.length}/118`);
}

const elementTarget = new URL('science-service/Data/scientific-elements.json', root);
const { kept } = applyReferenceData(elements);
if (kept.length) console.warn(`Reference values not used, the sources now have their own:\n${kept.join('\n')}`);
// A record's retrieved_at is the date of its most recently acquired source.
for (const element of elements) element.provenance.retrieved_at = element.provenance.sources.map(s => s.retrieved_at).sort().at(-1);
await writeFile(elementTarget, JSON.stringify(elements, null, 2) + '\n');
console.log(`Saved ${elements.length} elements, ${elements.reduce((n, e) => n + e.isotopes.length, 0)} isotope records.`);

// Compounds use the atomic masses written above.
await refreshAtlas(false, [], false, await buildCompounds());
