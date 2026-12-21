import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import test from "node:test";
import { catalogQuery, requestSnippets } from "../src/services/apiDocs.ts";

const contract = JSON.parse(readFileSync(new URL("../public/openapi.json", import.meta.url)));
const origin = "https://example.test";

test("builder encodes chemistry, Turkish text and punctuation as one value", () => {
  const value = 'Bakır & H₂O?x=1#Na+"';
  const path = catalogQuery("compounds", "  " + value, "slug,names.tr ", 10, 2);
  const url = new URL(path, origin);
  assert.equal(url.pathname, "/api/v2/compounds");
  assert.deepEqual(Object.fromEntries(url.searchParams), {
    q: value, fields: "slug,names.tr", pageSize: "10", page: "2",
  });
  assert.equal(catalogQuery("elements", " ", "", 5, 1), "/api/v2/elements?pageSize=5&page=1");
  const snippets = requestSnippets(url.href);
  for (const { code } of snippets) {
    assert.ok(code.includes(url.href));
    assert.ok(!code.includes("X-API-Key"));
  }
  assert.match(snippets[1].code, /Retry-After/);
  assert.match(snippets[2].code, /raise_for_status/);
});

test("all OpenAPI links resolve and public operations explain caching and throttling", () => {
  const ids = new Set();
  assert.deepEqual(contract.security, []);
  for (const [path, { get }] of Object.entries(contract.paths)) {
    assert.ok(get.operationId && !ids.has(get.operationId), path);
    ids.add(get.operationId);
    assert.equal(get.responses[429].$ref, "#/components/responses/RateLimited");
    if (path.endsWith("/coverage")) continue;
    assert.ok(get.parameters.some((item) => item.$ref === "#/components/parameters/IfNoneMatch"));
    assert.ok(get.responses[304] && get.responses[200].headers.ETag);
  }
  for (const [, ref] of JSON.stringify(contract).matchAll(/"\$ref":"#\/([^"]+)"/g)) {
    assert.ok(ref.split("/").reduce((node, key) => node?.[key], contract), ref);
  }
  const { RateLimited, InvalidQuery, RecordNotFound } = contract.components.responses;
  assert.equal(RateLimited.headers["Retry-After"].schema.minimum, 1);
  for (const response of [RateLimited, InvalidQuery, RecordNotFound]) {
    assert.ok(response.content["application/problem+json"]);
  }
});
