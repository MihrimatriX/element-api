/**
 * Contract check for the public scientific API (v2) against a running gateway or science-service: known facts,
 * projection, lists (filters, sort, ranges, paging, CSV), the analysis endpoints, the formula and equation
 * tools, errors, ETag/304, HEAD, public CORS and gzip. Behind the gateway also v1 compatibility and
 * private-route isolation. Prints a JSON summary; exit code 1 on the first difference.
 *
 * Run: node deploy/scripts/test-scientific-api.mjs   (SCIENCE_API_BASE overrides http://localhost:5000)
 *      standalone atlas: http://127.0.0.1:5080 · the API container of the platform: http://127.0.0.1:5009
 */
import assert from 'node:assert/strict';
import { setTimeout as sleep } from 'node:timers/promises';

const base = (process.env.SCIENCE_API_BASE ?? 'http://localhost:5000').replace(/\/+$/, '');
const E = '/api/v2/elements';
const C = '/api/v2/compounds';
let sent = 0;

/** Sends one request. This script makes more than the gateway's 60 per 10 seconds, so a 429 is waited out as Retry-After says. */
const send = async (path, options = {}) => {
  for (let attempt = 1; ; attempt++) {
    sent++;
    const response = await fetch(base + path, { ...options, signal: AbortSignal.timeout(20000) });
    if (response.status !== 429 || attempt === 5) return response;
    await sleep(Number(response.headers.get('retry-after') ?? 10) * 1000);
  }
};

/** GETs `path` and asserts the HTTP status; an error must be a problem document no cache keeps. Returns the response. */
const check = async (path, status = 200, headers = {}) => {
  const response = await send(path, { headers });
  assert.equal(response.status, status, `${path}: HTTP ${response.status}`);
  if (status >= 400 && path.startsWith('/api/v2')) {
    assert.match(response.headers.get('content-type') ?? '', /^application\/problem\+json/, path);
    assert.match(response.headers.get('cache-control') ?? '', /no-store/, path);
    const problem = await response.clone().json();
    assert.equal(problem.status, status, path);
    assert.ok(problem.title && problem.detail, `${path}: title and detail`);
    assert.equal(problem.instance, path.split('?')[0]);
  }
  return response;
};
const json = async path => (await check(path)).json();
const symbols = page => page.results.map(record => record.symbol);
const q = encodeURIComponent;

// --- Single records -----------------------------------------------------------------------------
const fullResponse = await check(`${E}/fe`);
const etag = fullResponse.headers.get('etag');
assert.match(etag ?? '', /^W\/"/, 'Element ETag');
assert.match(fullResponse.headers.get('cache-control') ?? '', /public, max-age=3600/);
const fullText = await fullResponse.text();
const fe = JSON.parse(fullText);
assert.equal(fe.symbol, 'Fe');
assert.equal(fe.atomic_properties.atomic_mass, 55.845);
assert.deepEqual(fe.atomic_properties.electrons_per_shell, [2, 8, 14, 2]);
assert.equal(fe.isotopes.length, 4);
await check(`${E}/not-an-element`, 404);
await check(`${E}/fe`, 304, { 'If-None-Match': etag });

// Projection: summary view must be much smaller; ?fields= returns only the requested top-level keys.
const summary = await (await check(`${E}/fe?view=summary`)).text();
const fields = await (await check(`${E}/fe?fields=symbol,names.tr,atomic_properties.radii_pm`)).text();
assert.ok(summary.length < fullText.length * .4);
assert.deepEqual(Object.keys(JSON.parse(fields)), ['symbol', 'names', 'atomic_properties']);

const aspirin = await json(`${C}/aspirin`);
assert.equal(aspirin.identifiers.pubchem_cid, 2244);
assert.equal(aspirin.molecular_properties.molecular_formula, 'C9H8O4');
assert.ok(aspirin.safety.toxicology.reported_values.length);
assert.equal(aspirin.safety.toxicology.ld50_oral_rat_mg_kg, null);
// A compound carries its own CAS number, a missing value is null, and an empty hazard list never reads as "safe".
const water = await json(`${C}/h2o`);
assert.deepEqual(water.identifiers.cas, ['7732-18-5']);
assert.deepEqual(water.safety.ghs.hazard_codes, []);
assert.match(water.safety.ghs.note, /not that the substance is safe/);
// Every quoted source has its licence, and codes that only a source with a non-commercial licence reports are marked.
const so3 = await json(`${C}/so3`);
assert.ok(so3.safety.ghs.hazard_codes.includes('H314'));
assert.deepEqual(so3.safety.ghs.non_commercial.hazard_codes, so3.safety.ghs.hazard_codes);
assert.ok(so3.provenance.quoted_sources.every(({ name, license, license_url }) => name && license && license_url));
assert.equal(so3.provenance.quoted_sources.find(({ name }) => name.includes('ECHA')).commercial_use, 'no');
assert.equal((await json(`${C}/b2h6`)).identifiers.inchi, null);
for (const [cid, slug] of [[24547, 'of2'], [83674, 'xef2'], [5943, 'ccl4']]) {
  assert.equal((await json(`${C}/${cid}?fields=slug`)).slug, slug);
}

// --- Lists --------------------------------------------------------------------------------------
// Paging keeps filters and projection, in the body and in the Link header.
const pageResponse = await check(`${E}?block=d&pageSize=3&fields=symbol&view=full`);
const page = await pageResponse.json();
assert.equal(page.results.length, 3);
assert.equal(pageResponse.headers.get('x-total-count'), String(page.info.count));
assert.ok(pageResponse.headers.get('link')?.includes(`<${page.info.next}>; rel="next"`), 'Link: next');
const nextResponse = await check(page.info.next);
const next = await nextResponse.json();
assert.equal(next.info.page, 2);
assert.deepEqual(Object.keys(next.results[0]), ['symbol']);
assert.match(nextResponse.headers.get('link') ?? '', /rel="prev"/);

const tr = await json(`${E}?q=tr&fields=symbol`);
assert.ok(tr.info.count > 0 && tr.info.count < 118);
assert.ok(symbols(tr).includes('N') && !symbols(tr).includes('H'));
const xenon = await json(`${C}?q=${q('XeF₂')}&fields=slug,identifiers.pubchem_cid`);
assert.ok(xenon.results.some(row => row.slug === 'xef2' && row.identifiers.pubchem_cid === 83674));

// One request holds a whole catalogue; sorting is by value with the unknown ones last.
const DENSITY = 'thermodynamic_properties.density_g_cm3.reported';
const byDensity = await json(`${E}?sort=-density&pageSize=250&fields=symbol,${DENSITY}`);
assert.equal(byDensity.results.length, 118);
assert.equal(byDensity.info.next, null);
const densities = byDensity.results.map(record => record.thermodynamic_properties.density_g_cm3.reported);
const known = densities.filter(value => value !== null);
assert.ok(known.length > 90);
assert.deepEqual(densities.slice(0, known.length), known.toSorted((a, b) => b - a), 'sort=-density');
assert.equal((await json(`${E}?density_min=10&density_max=20&fields=symbol`)).info.count,
  known.filter(value => value >= 10 && value <= 20).length, 'density range');

assert.deepEqual(symbols(await json(`${E}?ids=cu,fe,29&fields=symbol`)), ['Cu', 'Fe'], 'ids: caller order, no duplicates');
assert.ok(symbols(await json(`${E}?state=liquid&fields=symbol`)).includes('Hg'));
assert.ok((await json(`${E}?has=media.photo&fields=symbol`)).info.count > 0);
const elementsOf = record => record.composition.map(part => part.symbol);
for (const [query, holds] of [
  ['contains=fe,o', record => ['Fe', 'O'].every(symbol => elementsOf(record).includes(symbol))],
  ['made_of=h,c,o', record => elementsOf(record).every(symbol => ['H', 'C', 'O'].includes(symbol))],
  ['hazard=H225,H319', record => record.safety.ghs.hazard_codes.some(code => ['H225', 'H319'].includes(code))],
]) {
  const { results } = await json(`${C}?${query}&pageSize=250&fields=slug,composition,safety.ghs.hazard_codes`);
  assert.ok(results.length > 0 && results.every(holds), query);
}
const compounds = await json(`${C}?pageSize=250&fields=slug`);
assert.ok(compounds.info.count >= 214 && compounds.results.length === compounds.info.count);

// CSV: same rows, same projection, its own ETag.
const csvPath = `${E}?format=csv&ids=fe,cu&fields=symbol,atomic_number`;
const csv = await check(csvPath);
assert.equal(csv.headers.get('content-type'), 'text/csv; charset=utf-8');
assert.equal((await csv.text()).trimEnd(), 'symbol,atomic_number\r\nFe,26\r\nCu,29');
await check(csvPath, 304, { 'If-None-Match': csv.headers.get('etag') });

for (const query of ['view=bogus', 'fields=missing&q=no-match', 'pageSize=251', 'page=-2', 'ids=fe,zz', 'sort=bogus', 'density_min=2&density_max=1',
  'density_min=heavy', 'bogus_min=1', 'has=missing', 'state=plasma', 'format=xml', 'contains=fe']) await check(`${E}?${query}`, 400);
for (const query of ['state=gas', 'contains=zz', 'category=noble']) await check(`${C}?${query}`, 400);

// --- Around one element -------------------------------------------------------------------------
assert.equal((await json(`${E}/fe/compounds?fields=slug`)).info.count, (await json(`${C}?contains=fe&fields=slug`)).info.count);
await check(`${E}/zz/compounds`, 404);
const near = await json(`${E}/fe/neighbors`);
assert.deepEqual([near.element, near.previous, near.next, near.below].map(element => element.symbol), ['Fe', 'Mn', 'Co', 'Ru']);
assert.equal(near.above, null);
const compared = await json(`${E}/compare?ids=fe,cu&properties=density,melting_point`);
assert.deepEqual(compared.properties.map(({ key, highest, lowest }) => [key, highest, lowest]), [['density', 'Cu', 'Fe'], ['melting_point', 'Fe', 'Cu']]);
await check(`${E}/compare?ids=fe`, 400);
const random = await check(`${E}/random?block=f&fields=symbol,classification.block`);
assert.equal((await random.json()).classification.block, 'f');
assert.match(random.headers.get('cache-control') ?? '', /no-store/);
assert.equal(random.headers.get('etag'), null);
await check(`${C}/random?made_of=he`, 404);

// --- Reference and analysis ---------------------------------------------------------------------
const index = await json('/api/v2');
assert.equal(index.data.elements, 118);
assert.equal(index.data.compounds, compounds.info.count);
assert.ok(index.endpoints.length > 10 && index.endpoints.every(endpoint => endpoint.path.startsWith('/api/v2') && endpoint.description));
const found = await json('/api/v2/search?q=demir');
assert.deepEqual([found.results[0].symbol, found.results[0].type, found.results[0].match], ['Fe', 'element', 'exact']);
assert.equal((await json(found.results[0].href)).symbol, 'Fe');
await check('/api/v2/search', 400);
const classes = await json('/api/v2/classifications');
const blocks = Object.fromEntries(classes.blocks.map(block => [block.value, block.count]));
assert.equal(blocks.s + blocks.p + blocks.d + blocks.f, 118);
assert.equal((await json(`${E}?block=s,p&fields=symbol`)).info.count, blocks.s + blocks.p, 'a comma means OR');
assert.equal((await json(classes.states.find(state => state.value === 'liquid').href)).info.count,
  classes.states.find(state => state.value === 'liquid').count);
const properties = await json('/api/v2/properties');
assert.equal(properties.results.length, properties.info.count);
const density = await json(properties.results.find(property => property.key === 'density').href);
assert.equal(density.values.length, 118);
assert.equal(density.statistics.count, known.length);
assert.equal(density.statistics.count + density.statistics.missing, 118);
assert.equal(density.values.find(entry => entry.rank === 1).value, known[0]);
assert.equal((await json('/api/v2/properties/density?group_by=block')).groups.length, 4);
await check('/api/v2/properties/bogus', 404);
const coverage = await json('/api/v2/coverage');
assert.deepEqual([coverage.elements, coverage.compounds], [118, compounds.info.count]);
const openapi = await json('/api/v2/openapi.json');
assert.match(openapi.openapi, /^3\./);
await check('/api/v2/no-such-endpoint', 404);

// --- Tools --------------------------------------------------------------------------------------
const molarMass = '/api/v2/tools/molar-mass';
const vitriol = await json(`${molarMass}?formula=${q('CuSO4·5H2O')}&mass_g=10`);
assert.ok(Math.abs(vitriol.molar_mass_g_mol - 249.68) < .02, `CuSO4·5H2O: ${vitriol.molar_mass_g_mol}`);
assert.equal(vitriol.atom_count, 21);
assert.ok(Math.abs(vitriol.composition.reduce((sum, part) => sum + part.mass_percent, 0) - 100) < .05);
assert.ok(Math.abs(vitriol.conversion.moles - 10 / vitriol.molar_mass_g_mol) < 1e-4);
assert.equal((await json(`${molarMass}?formula=${q('SO4^2-')}`)).charge, -2);
assert.ok((await json(`${molarMass}?formula=H2O`)).known_compounds.some(compound => compound.slug === 'h2o'));
for (const query of ['', `?formula=Xx2`, `?formula=${q('(H2O')}`, '?formula=H2O&mass_g=1&moles=1']) await check(molarMass + query, 400);
const balance = equation => `/api/v2/tools/balance?equation=${q(equation)}`;
assert.equal((await json(balance('Fe + O2 -> Fe2O3'))).balanced, '4 Fe + 3 O2 -> 2 Fe2O3');
const redox = await json(balance('MnO4^- + Fe^2+ + H+ -> Mn^2+ + Fe^3+ + H2O'));
assert.deepEqual([...redox.reactants, ...redox.products].map(species => species.coefficient), [1, 5, 8, 1, 5, 4]);
await check(balance('Fe + O2'), 400);
await check(balance('H2O -> CO2'), 422);
await check(balance('C + O2 -> CO + CO2'), 422);

// --- HTTP ---------------------------------------------------------------------------------------
// HEAD answers like GET without the body.
for (const path of ['/api/v2', `${E}/fe`, `${C}?pageSize=5`, '/api/v2/search?q=fe', '/api/v2/coverage']) {
  const head = await send(path, { method: 'HEAD' });
  assert.equal(head.status, 200, `HEAD ${path}: HTTP ${head.status}`);
  assert.equal((await head.text()).length, 0);
}
assert.equal((await send(`${E}/fe`, { method: 'HEAD' })).headers.get('etag'), etag);
assert.equal((await send(`${E}/fe`, { method: 'HEAD', headers: { 'If-None-Match': etag } })).status, 304);
// Read-only: any other method is a 405 that names the two it answers. The gateway adds the OPTIONS of its preflights.
const post = await send(E, { method: 'POST' });
assert.equal(post.status, 405);
assert.deepEqual((post.headers.get('allow') ?? '').split(/,\s*/).filter((method) => method !== 'OPTIONS').sort(), ['GET', 'HEAD']);

// Public read API: open CORS for GET and preflight, the caller's request id, gzip for large pages.
const publicGet = await check(`${E}/fe`, 200, { Origin: 'https://example.net', 'X-Request-Id': 'contract-check' });
assert.equal(publicGet.headers.get('access-control-allow-origin'), '*');
const exposed = (publicGet.headers.get('access-control-expose-headers') ?? '').toLowerCase().split(/,\s*/);
for (const header of ['etag', 'retry-after', 'link', 'x-total-count']) assert.ok(exposed.includes(header), `exposed: ${header}`);
assert.equal(publicGet.headers.get('x-request-id'), 'contract-check');
const preflight = await send(E, {
  method: 'OPTIONS',
  headers: { Origin: 'https://example.net', 'Access-Control-Request-Method': 'GET', 'Access-Control-Request-Headers': 'if-none-match' },
});
assert.equal(preflight.status, 204);
assert.equal(preflight.headers.get('access-control-allow-origin'), '*');
const compressed = await check(`${E}?view=full&pageSize=250`, 200, { 'Accept-Encoding': 'gzip' });
assert.equal(compressed.headers.get('content-encoding'), 'gzip');

// v1 and the private routes exist only behind the gateway; science-service answers /api/v1 with a JSON 404.
const v1 = await send('/api/v1/elements/fe');
const hasGateway = v1.status !== 404;
if (hasGateway) {
  // v1 stays compatible; private routes must not inherit the public CORS policy.
  const legacy = await json('/api/v1/elements/fe');
  assert.equal(legacy.symbol, 'Fe');
  assert.ok(legacy.market);
  const privateResponse = await check('/api/v1/me/wallet', 401, { Origin: 'https://example.net' });
  assert.notEqual(privateResponse.headers.get('access-control-allow-origin'), '*');
} else {
  assert.match(v1.headers.get('content-type') ?? '', /^application\/problem\+json/);
}

console.log(JSON.stringify({
  passed: true,
  base,
  profile: hasGateway ? 'gateway' : 'science-service alone',
  requests: sent,
  elements: 118,
  compounds: compounds.info.count,
  properties: properties.info.count,
  fullBytes: Buffer.byteLength(fullText),
  summaryBytes: Buffer.byteLength(summary),
  fieldsBytes: Buffer.byteLength(fields),
  summaryReduction: `${(100 * (1 - summary.length / fullText.length)).toFixed(1)}%`,
  checks: ['scientific facts', 'projection', 'paging and Link', 'name and formula search', 'sort and ranges', 'filters', 'CSV', '400/404/422 problems',
    'neighbors, compare, random', 'index, search, classifications, properties, coverage, openapi', 'molar mass and balancing', 'ETag 304', 'HEAD',
    'public CORS GET/preflight', 'request id', 'gzip', ...(hasGateway ? ['v1 compatibility', 'private route isolation'] : ['v1 absent (JSON 404)'])],
}, null, 2));
