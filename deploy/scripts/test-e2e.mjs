/**
 * End-to-end regression against the running local stack (gateway on :5000 by default).
 * Uses only the local simulation: creates isolated throwaway accounts and never uses real payments.
 * Covers the catalog, input validation, idempotent checkout, the buy saga, holdings, compound
 * orders, desk sells, concurrency guards, order cancellation, the wallet ledger and the cookie
 * web session (sign-in, cross-site refusal, refresh, sign-out).
 *
 * Run: node deploy/scripts/test-e2e.mjs   (API_BASE overrides the gateway URL; must stay local)
 */
import assert from 'node:assert/strict';
import { randomUUID } from 'node:crypto';

const base = process.env.API_BASE || 'http://localhost:5000';
if (!['localhost', '127.0.0.1'].includes(new URL(base).hostname)) throw new Error('Run this test against a local simulation.');
const STARTING_BALANCE = 10000;
const MAX_RATE_LIMIT_RETRIES = 4;

let passed = 0;
/** Runs synchronous assertions for one named check and counts it as passed. */
const check = (name, test) => {
  test();
  passed++;
  console.log(`PASS ${name}`);
};
const pause = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

/**
 * Calls the API and asserts the status code (`expected` may be one code or a list).
 * Retries after HTTP 429 so the gateway rate limit does not make the suite flaky.
 * Returns parsed JSON, the raw text, or null for an empty body.
 */
async function call(path, { method = 'GET', body, key, headers = {}, expected = 200, origin = base, retry = 0 } = {}) {
  const requestHeaders = {
    ...(body !== undefined ? { 'Content-Type': 'application/json' } : {}),
    ...(key ? { 'X-API-Key': key } : {}),
    ...headers,
  };
  const response = await fetch(`${origin}${path}`, {
    method,
    headers: requestHeaders,
    body: body === undefined ? undefined : JSON.stringify(body),
    signal: AbortSignal.timeout(15000),
  });
  const text = await response.text();
  if (response.status === 429 && retry < MAX_RATE_LIMIT_RETRIES) {
    await pause(1100);
    return call(path, { method, body, key, headers, expected, origin, retry: retry + 1 });
  }
  assert.ok([expected].flat().includes(response.status), `${method} ${path}: expected ${expected}, got ${response.status}: ${text.slice(0, 250)}`);
  const isJson = response.headers.get('content-type')?.includes('json');
  return text && isJson ? JSON.parse(text) : text || null;
}

/** `name=value` pairs and attributes of the session cookies a response sets, by cookie name. */
function setCookies(response) {
  const cookies = {};
  for (const line of response.headers.getSetCookie()) {
    const [pair, ...attributes] = line.split(/;\s*/);
    const at = pair.indexOf('=');
    cookies[pair.slice(0, at)] = { value: pair.slice(at + 1), attributes: attributes.map((a) => a.toLowerCase()) };
  }
  return cookies;
}

/**
 * One request the way a browser on the site sends it with the session cookies (ADR 0009):
 * `Sec-Fetch-Site` tells the gateway where it comes from. Returns the raw response.
 */
async function browserCall(path, { method = 'GET', cookies = {}, site = 'same-origin', headers = {} } = {}) {
  const cookie = Object.entries(cookies).map(([name, value]) => `${name}=${value}`).join('; ');
  return fetch(`${base}${path}`, {
    method,
    headers: { ...(cookie ? { Cookie: cookie } : {}), ...(site ? { 'Sec-Fetch-Site': site } : {}), ...headers },
    signal: AbortSignal.timeout(15000),
  });
}

/** Registers a fresh account, logs in and returns a new API key for it. */
async function createAccount() {
  const email = `e2e-${randomUUID()}@element.test`;
  const password = 'Element-Test123!';
  await call('/api/v1/auth/register', { method: 'POST', body: { firstName: 'E2E', lastName: 'Test', email, password }, expected: [200, 201] });
  const login = await call('/api/v1/auth/login', { method: 'POST', body: { email, password } });
  const { apiKey } = await call('/api/v1/api-keys/generate', {
    method: 'POST',
    headers: { Authorization: `Bearer ${login.token}` },
    body: { description: 'Local regression test', rateLimitTps: 50 },
    expected: [200, 201],
  });
  assert.ok(apiKey);
  return apiKey;
}

/** Polls an order until the saga completes (fails fast on "Failed"); a completed order must have a tracking number. */
async function waitForCompletedOrder(id, key) {
  for (let attempt = 0; attempt < 45; attempt++) {
    const order = await call(`/api/v1/orders/${id}`, { key });
    assert.notEqual(order.status, 'Failed', `Order failed: ${id}`);
    if (order.status === 'Completed') {
      assert.ok(order.trackingNumber);
      return order;
    }
    await pause(1000);
  }
  throw new Error(`Order did not complete: ${id}`);
}

/** AssetsCredited is async after Completed — poll holdings until `isReady(rows)` holds. */
async function waitForHoldings(key, isReady, label = 'holdings') {
  for (let attempt = 0; attempt < 30; attempt++) {
    const rows = await call('/api/v1/me/holdings', { key });
    if (isReady(rows)) return rows;
    await pause(500);
  }
  throw new Error(`${label} not ready`);
}

/**
 * Polls `read` every 500 ms until `isSettled(value)` has held four times in a row, and returns the last
 * value. For effects that arrive over the bus and may be followed by a late one (a debit after a cancel).
 */
async function waitUntilSettled(read, isSettled, label) {
  let inARow = 0;
  for (let attempt = 0; attempt < 60; attempt++) {
    const value = await read();
    inARow = isSettled(value) ? inARow + 1 : 0;
    if (inARow === 4) return value;
    await pause(500);
  }
  throw new Error(`${label} did not settle`);
}

/** Reads the whole wallet ledger, newest first, by following `nextCursor` in pages of `pageSize`. */
async function fetchLedger(key, pageSize) {
  const lines = [];
  let cursor = null;
  do {
    const query = new URLSearchParams({ limit: String(pageSize), ...(cursor ? { cursor } : {}) });
    const page = await call(`/api/v1/me/ledger?${query}`, { key });
    assert.ok(page.entries.length <= pageSize, 'a page is never longer than its limit');
    lines.push(...page.entries);
    cursor = page.nextCursor;
  } while (cursor);
  return lines;
}

/** Follows the `info.next` links of a paginated list and returns every result. */
async function fetchAllPages(firstPath) {
  const results = [];
  let next = firstPath;
  while (next) {
    const page = await call(next);
    results.push(...page.results);
    next = page.info.next ? new URL(page.info.next).pathname + new URL(page.info.next).search : null;
  }
  return results;
}

try {
  // Public catalog: real elements only, scientific values with units and sources.
  const catalog = await call('/api/v1/elements?pageSize=100');
  check('118 real elements', () => assert.equal(catalog.info.count, 118));
  await call('/api/v1/elements/119', { expected: 404 });
  check('hypothetical element hidden', () => {});
  const hydrogen = await call('/api/v1/elements/h');
  check('scientific units, known value and source', () => {
    assert.equal(hydrogen.detail.electronegativity, 2.2);
    assert.equal(hydrogen.detail.block, 's');
    assert.equal(hydrogen.units.density, 'g/cm3');
    assert.ok(hydrogen.density > 0 && hydrogen.density < 0.0001);
    assert.ok(hydrogen.sourceUrl.includes('pubchem'));
    assert.equal(hydrogen.market.priceSource, 'simulation');
  });
  const helium = await call('/api/v1/elements/he');
  check('unknown scientific values stay null', () => assert.equal(helium.detail.electronegativity, null));

  const products = await fetchAllPages('/api/v1/compounds?pageSize=100');
  check('118 pure element products and 50 sourced compounds', () => {
    assert.equal(products.filter((p) => p.slug.startsWith('elemental-')).length, 118);
    assert.equal(products.filter((p) => p.properties?.pubChemId).length, 50);
    assert.equal(new Set(products.map((p) => p.slug)).size, products.length);
  });
  const salt = await call('/api/v1/compounds/nacl');
  check('compound scientific properties', () => {
    assert.equal(salt.properties.molecularWeight, 58.44);
    assert.equal(salt.properties.molecularWeightUnit, 'g/mol');
  });

  // Private routes: no key, or a forged X-User-Id sent straight to the wallet service, must be rejected.
  await call('/api/v1/orders', { expected: 401 });
  await call('/api/v1/me/wallet', { origin: 'http://localhost:5005', headers: { 'X-User-Id': randomUUID() }, expected: 401 });
  check('private endpoints reject unauthenticated and forged identity', () => {});

  const key = await createAccount();
  const wallet = await call('/api/v1/me/wallet', { key });
  check('initial 10000 Kredi balance', () => {
    assert.equal(wallet.balanceElx, STARTING_BALANCE);
    assert.equal(wallet.currency, 'KREDI');
  });

  for (const quantity of [0, -1, '1', null, 0.00001, 1000001, {}, [1]]) {
    await call('/api/v1/orders', { method: 'POST', key, body: { elementSymbol: 'Au', quantity }, expected: 400 });
  }
  await call('/api/v1/orders/not-a-uuid', { key, expected: 404 });
  await call('/api/v1/orders/search?page=-1', { key, expected: 400 });
  check('invalid input fails without crashing the service', () => {});

  // Idempotent checkout: the same Idempotency-Key sent twice at once must create exactly one order.
  const id = randomUUID();
  const request = { method: 'POST', key, headers: { 'Idempotency-Key': id }, body: { elementSymbol: 'Au', quantity: 1 }, expected: [200, 202] };
  const simultaneous = await Promise.all([call('/api/v1/orders', request), call('/api/v1/orders', request)]);
  check('concurrent duplicate checkout creates one order', () => assert.ok(simultaneous.every((o) => o.id === id)));
  const order = await waitForCompletedOrder(id, key);
  await call('/api/v1/orders', { ...request, body: { elementSymbol: 'Au', quantity: 2 }, expected: 409 });
  check('same request key cannot buy a different quantity', () => {});
  const replay = await call('/api/v1/orders', request);
  const afterBuy = await call('/api/v1/me/wallet', { key });
  const orders = await call('/api/v1/orders', { key });
  const holdings = await waitForHoldings(
    key,
    (h) => h.length === 1 && h[0].grams === 1 && h[0].compoundSlug === 'elemental',
  );
  check('payment, shipment and holdings complete exactly once', () => {
    assert.equal(orders.length, 1);
    assert.equal(replay.totalPrice, order.totalPrice);
    assert.ok(Math.abs(afterBuy.balanceElx - (STARTING_BALANCE - order.totalPrice)) < 0.00001);
    assert.equal(holdings.length, 1);
    assert.equal(holdings[0].grams, 1);
    assert.equal(holdings[0].compoundSlug, 'elemental');
  });

  const other = await createAccount();
  await call(`/api/v1/orders/${id}`, { key: other, expected: 404 });
  check('orders isolated between accounts', () => {});

  // Compound orders keep their own holding and sell at the compound's price.
  const saltOrder = await call('/api/v1/orders', { method: 'POST', key, body: { elementSymbol: 'Na', quantity: 10, compoundSlug: 'nacl' }, expected: 202 });
  await waitForCompletedOrder(saltOrder.id, key);
  const saltHoldings = await waitForHoldings(
    key,
    (h) => h.find((x) => x.compoundSlug === 'nacl')?.grams === 10,
    'nacl holdings',
  );
  check('compound has its own holding', () => {
    assert.equal(saltHoldings.find((h) => h.compoundSlug === 'nacl')?.grams, 10);
    assert.ok(!saltHoldings.some((h) => h.symbol === 'NA' && h.compoundSlug === 'elemental'));
  });
  await call('/api/v1/desk/sell', { method: 'POST', key, body: { symbol: 'Na', grams: 1 }, expected: 400 });
  check('compound cannot be sold as a pure element', () => {});
  const beforeSell = await call('/api/v1/me/wallet', { key });
  // The sale is sent twice with one Idempotency-Key, as a client does after a timeout. Without the key the
  // second request would be refused (nothing left to sell); with it the first sale is replayed, credited once.
  const sellSalt = { method: 'POST', key, headers: { 'Idempotency-Key': randomUUID() }, body: { symbol: 'Na', grams: 10, compoundSlug: 'nacl' } };
  const soldSalt = await call('/api/v1/desk/sell', sellSalt);
  const replayedSalt = await call('/api/v1/desk/sell', sellSalt);
  check('retried sale with the same Idempotency-Key is not sold twice', () => assert.equal(replayedSalt.proceedsElx, soldSalt.proceedsElx));
  const afterSell = await call('/api/v1/me/wallet', { key });
  check('compound sale uses product price and credits wallet', () => {
    assert.ok(soldSalt.proceedsElx > 0);
    assert.ok(soldSalt.proceedsElx < saltOrder.totalPrice * 1.2);
    assert.ok(Math.abs(afterSell.balanceElx - beforeSell.balanceElx - soldSalt.proceedsElx) < 0.00001);
  });

  // Two simultaneous sells of the only gram: exactly one may succeed.
  const sell = { method: 'POST', key, body: { symbol: 'Au', grams: 1 }, expected: [200, 400] };
  const sold = await Promise.all([call('/api/v1/desk/sell', sell), call('/api/v1/desk/sell', sell)]);
  check('concurrent sales cannot oversell holdings', () => assert.equal(sold.filter((r) => r.proceedsElx > 0).length, 1));
  const empty = await call('/api/v1/me/holdings', { key });
  check('sold products removed from holdings', () => assert.deepEqual(empty, []));

  // Cancel. A delivered order is too late, and an order is only ever cancelled by its own account.
  const cancelOf = (orderId) => `/api/v1/orders/${orderId}/cancel`;
  const delivered = await call(cancelOf(id), { method: 'POST', key, expected: 409 });
  await call(cancelOf(id), { method: 'POST', key: other, expected: 404 });
  await call(cancelOf(id), { method: 'POST', expected: 401 });
  check('a delivered order cannot be cancelled, and no order by another account', () => {
    assert.equal(delivered.reason, 'ORDER_NOT_CANCELLABLE');
    assert.equal(delivered.orderStatus, 'Completed');
  });

  // A cancel sent right after checkout races the saga, which needs well under a second for a healthy
  // order. Either side may win; the customer must end with the credit or with the grams, never neither.
  const beforeRace = await call('/api/v1/me/wallet', { key });
  const raced = await call('/api/v1/orders', { method: 'POST', key, body: { elementSymbol: 'Fe', quantity: 1 }, expected: 202 });
  const answer = await call(cancelOf(raced.id), { method: 'POST', key, expected: [200, 409] });
  const ironOf = (rows) => rows.find((row) => row.symbol === 'FE')?.grams ?? 0;
  if (answer.status === 'Failed') {
    const repeat = await call(cancelOf(raced.id), { method: 'POST', key });
    assert.equal(repeat.status, 'Failed');
    // A debit that was already on its way is refunded; wait until the balance stays where it was.
    await waitUntilSettled(
      () => call('/api/v1/me/wallet', { key }),
      (now) => Math.abs(now.balanceElx - beforeRace.balanceElx) < 0.00001,
      'the balance after a cancelled order',
    );
    assert.equal((await call(`/api/v1/orders/${raced.id}`, { key })).status, 'Failed');
    assert.equal(ironOf(await call('/api/v1/me/holdings', { key })), 0);
  } else {
    assert.equal(answer.reason, 'ORDER_NOT_CANCELLABLE');
    await waitForCompletedOrder(raced.id, key);
    await waitForHoldings(key, (rows) => ironOf(rows) === 1, 'holdings of the order that was too late to cancel');
    const paid = await call('/api/v1/me/wallet', { key });
    assert.ok(Math.abs(paid.balanceElx - (beforeRace.balanceElx - raced.totalPrice)) < 0.00001);
  }
  check(`cancel right after checkout leaves the credit or the grams (${answer.status === 'Failed' ? 'cancelled' : 'too late'})`, () => {});

  // The ledger explains the balance. Pages of two force several cursor hops over the same lines.
  const ledger = await fetchLedger(key, 2);
  const closing = await call('/api/v1/me/wallet', { key });
  check('ledger lists every movement once, newest first, and adds up to the balance', () => {
    assert.equal(new Set(ledger.map((line) => line.id)).size, ledger.length);
    for (let i = 1; i < ledger.length; i++) assert.ok(Date.parse(ledger[i - 1].createdAt) >= Date.parse(ledger[i].createdAt));
    assert.equal(ledger.at(-1).kind, 'grant');
    assert.ok(ledger.some((line) => line.kind === 'buy' && line.orderId === saltOrder.id && line.deltaElx < 0));
    assert.ok(ledger.some((line) => line.kind === 'sell' && line.compoundSlug === 'nacl' && line.deltaElx > 0));
    assert.ok(Math.abs(ledger.reduce((sum, line) => sum + line.deltaElx, 0) - closing.balanceElx) < 0.0001);
  });
  await call('/api/v1/me/ledger?cursor=yesterday', { key, expected: 400 });
  check('ledger refuses a cursor it did not issue', () => {});
  // The web session: two httpOnly cookies instead of a token in browser storage (ADR 0009).
  const webEmail = `e2e-web-${randomUUID()}@element.test`;
  await call('/api/v1/auth/register', { method: 'POST', body: { firstName: 'E2E', lastName: 'Web', email: webEmail, password: 'Element-Test123!' }, expected: [200, 201] });
  const signIn = await fetch(`${base}/api/v1/auth/login`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', 'Sec-Fetch-Site': 'same-origin' },
    body: JSON.stringify({ email: webEmail, password: 'Element-Test123!' }),
    signal: AbortSignal.timeout(15000),
  });
  const issued = setCookies(signIn);
  check('sign-in sets httpOnly, SameSite=Strict session and refresh cookies', () => {
    assert.equal(signIn.status, 200);
    for (const name of ['element_session', 'element_refresh']) {
      assert.ok(issued[name]?.value, `${name} is set`);
      assert.ok(issued[name].attributes.includes('httponly'), `${name} is httpOnly`);
      assert.ok(issued[name].attributes.includes('samesite=strict'), `${name} is SameSite=Strict`);
    }
    assert.ok(issued.element_refresh.attributes.includes('path=/api/v1/auth/session'));
  });
  const access = { element_session: issued.element_session.value };
  const byCookie = await browserCall('/api/v1/me/wallet', { cookies: access });
  check('the session cookie opens the wallet without an API key', () => assert.equal(byCookie.status, 200));
  const crossSite = await browserCall('/api/v1/orders', { method: 'POST', cookies: access, site: 'cross-site', headers: { Origin: 'https://evil.example' } });
  const noOrigin = await browserCall('/api/v1/orders', { method: 'POST', cookies: access, site: null });
  check('a state-changing request with the cookie from another site, or from nowhere, is refused', () => {
    assert.equal(crossSite.status, 403);
    assert.equal(noOrigin.status, 403);
  });
  const renewed = await browserCall('/api/v1/auth/session/refresh', { method: 'POST', cookies: { element_refresh: issued.element_refresh.value } });
  const rotated = setCookies(renewed);
  check('refresh hands out a new access and refresh cookie', () => {
    assert.equal(renewed.status, 200);
    assert.ok(rotated.element_session?.value && rotated.element_session.value !== issued.element_session.value);
    assert.ok(rotated.element_refresh?.value && rotated.element_refresh.value !== issued.element_refresh.value);
  });
  const current = { element_session: rotated.element_session.value, element_refresh: rotated.element_refresh.value };
  const signOut = await browserCall('/api/v1/auth/session/logout', { method: 'POST', cookies: current });
  const afterSignOut = await browserCall('/api/v1/me/wallet', { cookies: { element_session: current.element_session } });
  const refreshAfterSignOut = await browserCall('/api/v1/auth/session/refresh', { method: 'POST', cookies: { element_refresh: current.element_refresh } });
  check('sign-out ends the session at once, at the gateway too', () => {
    assert.equal(signOut.status, 204);
    assert.equal(afterSignOut.status, 401);
    assert.equal(refreshAfterSignOut.status, 401);
  });
  console.log(`\n${passed} end-to-end checks passed.`);
} catch (error) {
  console.error(`FAIL after ${passed} checks:`, error.message);
  process.exitCode = 1;
}
