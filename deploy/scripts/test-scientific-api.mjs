/**
 * Contract check for the public scientific API (v2) against a running gateway or science service:
 * known facts, field projection, pagination, validation errors, ETag/304, public CORS, gzip,
 * the aspirin example, v1 compatibility and private-route isolation. Prints a JSON summary.
 *
 * Run: node deploy/scripts/test-scientific-api.mjs   (SCIENCE_API_BASE overrides http://localhost:5000)
 */
import assert from 'node:assert/strict';

const base = (process.env.SCIENCE_API_BASE ?? 'http://localhost:5000').replace(/\/+$/, '');

/** GETs `path` and asserts the HTTP status; returns the response for further checks. */
const check = async (path, status = 200, headers = {}) => {
  const response = await fetch(base + path, { headers, signal: AbortSignal.timeout(20000) });
  assert.equal(response.status, status, `${path}: HTTP ${response.status}`);
  return response;
};

// Known facts for iron.
const fullResponse = await check('/api/v2/elements/fe');
assert.ok(fullResponse.headers.get('etag'), 'Element ETag');
assert.match(fullResponse.headers.get('cache-control') ?? '', /max-age=3600/);
const fullText = await fullResponse.text();
const fe = JSON.parse(fullText);
assert.equal(fe.symbol, 'Fe');
assert.equal(fe.atomic_properties.atomic_mass, 55.845);
assert.deepEqual(fe.atomic_properties.electrons_per_shell, [2, 8, 14, 2]);
assert.equal(fe.isotopes.length, 4);

// Projection: summary view must be much smaller; ?fields= returns only the requested top-level keys.
const summary = await (await check('/api/v2/elements/fe?view=summary')).text();
const fields = await (await check('/api/v2/elements/fe?fields=symbol,names.tr,atomic_properties.radii_pm')).text();
assert.ok(summary.length < fullText.length * .4);
assert.deepEqual(Object.keys(JSON.parse(fields)), ['symbol', 'names', 'atomic_properties']);

// Pagination keeps filters and projection on the `next` link.
const page = await (await check('/api/v2/elements?block=d&pageSize=3&fields=symbol&view=full')).json();
assert.equal(page.results.length, 3);
const next = await (await check(page.info.next)).json();
assert.equal(next.info.page, 2);
assert.deepEqual(Object.keys(next.results[0]), ['symbol']);

const tr = await (await check('/api/v2/elements?q=tr&fields=symbol')).json();
assert.ok(tr.info.count > 0 && tr.info.count < 118);
assert.ok(tr.results.some(row => row.symbol === 'N'));
assert.ok(!tr.results.some(row => row.symbol === 'H'));
const xenon = await (await check('/api/v2/compounds?q=XeF₂&fields=slug,identifiers.pubchem_cid')).json();
assert.ok(xenon.results.some(row => row.slug === 'xef2' && row.identifiers.pubchem_cid === 83674));
for (const [cid, slug] of [[24547, 'of2'], [83674, 'xef2']]) {
  const hit = await (await check(`/api/v2/compounds/${cid}?fields=slug`)).json();
  assert.equal(hit.slug, slug);
}

// Validation and caching.
for (const q of ['?view=bogus', '?fields=missing&q=no-match', '?pageSize=101', '?page=-2']) await check('/api/v2/elements' + q, 400);
await check('/api/v2/elements/not-an-element', 404);
await check('/api/v2/elements/fe', 304, { 'If-None-Match': fullResponse.headers.get('etag') });

// Public read API: open CORS for GET and preflight, gzip for large pages.
const publicGet = await check('/api/v2/elements/fe', 200, { Origin: 'https://example.net' });
assert.equal(publicGet.headers.get('access-control-allow-origin'), '*');
const exposed = (publicGet.headers.get('access-control-expose-headers') ?? '').toLowerCase().split(/,\s*/);
assert.ok(exposed.includes('etag') && exposed.includes('retry-after'));
const preflight = await fetch(base + '/api/v2/elements', {
  method: 'OPTIONS',
  headers: { Origin: 'https://example.net', 'Access-Control-Request-Method': 'GET', 'Access-Control-Request-Headers': 'if-none-match' },
});
assert.equal(preflight.status, 204);
assert.equal(preflight.headers.get('access-control-allow-origin'), '*');
const compressed = await check('/api/v2/elements?view=full&pageSize=100', 200, { 'Accept-Encoding': 'gzip' });
assert.equal(compressed.headers.get('content-encoding'), 'gzip');

// Compounds: aspirin example record and catalogue size.
const aspirin = await (await check('/api/v2/compounds/aspirin')).json();
assert.equal(aspirin.identifiers.pubchem_cid, 2244);
assert.equal(aspirin.molecular_properties.molecular_formula, 'C9H8O4');
assert.ok(aspirin.safety.toxicology.reported_values.length);
assert.equal(aspirin.safety.toxicology.ld50_oral_rat_mg_kg, null);
const compounds = await (await check('/api/v2/compounds?pageSize=100')).json();
assert.ok(compounds.info.count >= 214);

// v1 and the private routes exist only behind the gateway; the standalone atlas answers /api/v1 with a JSON 404.
const hasGateway = (await fetch(base + '/api/v1', { signal: AbortSignal.timeout(20000) })).status === 200;
if (hasGateway) {
  // v1 stays compatible; private routes must not inherit the public CORS policy.
  const legacy = await (await check('/api/v1/elements/fe')).json();
  assert.equal(legacy.symbol, 'Fe');
  assert.ok(legacy.market);
  const privateResponse = await check('/api/v1/me/wallet', 401, { Origin: 'https://example.net' });
  assert.notEqual(privateResponse.headers.get('access-control-allow-origin'), '*');
} else {
  await check('/api/v1/elements/fe', 404);
}

console.log(JSON.stringify({
  passed: true,
  elements: 118,
  compounds: compounds.info.count,
  fullBytes: Buffer.byteLength(fullText),
  summaryBytes: Buffer.byteLength(summary),
  fieldsBytes: Buffer.byteLength(fields),
  summaryReduction: `${(100 * (1 - summary.length / fullText.length)).toFixed(1)}%`,
  profile: hasGateway ? 'gateway' : 'standalone atlas',
  checks: ['scientific facts', 'projection', 'pagination', 'name search', 'subscripts and CIDs', '400/404', 'ETag 304', 'public CORS GET/preflight', 'gzip', 'aspirin',
    ...(hasGateway ? ['v1 compatibility', 'private route isolation'] : ['v1 absent (JSON 404)'])],
}, null, 2));
