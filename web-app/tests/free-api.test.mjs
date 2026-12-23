import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import test from "node:test";
import {
  COMPOUND_PROPERTIES,
  ELEMENT_PROPERTIES,
  QUERY_PARAMETERS,
  REQUEST_FORMS,
  ROUTE_GROUPS,
  SCIENCE_ENDPOINTS,
  examplesOf,
} from "../src/components/developer/endpoints.ts";
import { catalogQuery, requestPath, requestSnippets } from "../src/services/apiDocs.ts";

const contract = JSON.parse(readFileSync(new URL("../public/openapi.json", import.meta.url)));
const origin = "https://example.test";
const resolve = (node) =>
  node.$ref ? node.$ref.slice(2).split("/").reduce((at, key) => at?.[key], contract) : node;
const queryNames = (path) =>
  contract.paths[path].get.parameters.map(resolve).filter((item) => item.in === "query").map((item) => item.name);
/** The documented path a concrete URL belongs to; literal segments win over {placeholders}. */
const templateOf = (pathname) =>
  Object.keys(contract.paths)
    .filter((path) => new RegExp(`^${path.replace(/\{[^}]+\}/g, "[^/]+")}$`).test(pathname))
    .sort((a, b) => a.split("{").length - b.split("{").length)[0];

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

test("builder turns sort direction, a range and path parts into API parameters", () => {
  assert.equal(
    catalogQuery("elements", "", "symbol,names.tr", 5, 1, {
      sort: "density", direction: "-", range: "melting_point", min: "1500", max: "", state: "solid",
    }),
    "/api/v2/elements?fields=symbol,names.tr&sort=-density&state=solid&pageSize=5&page=1&melting_point_min=1500",
  );
  // A direction without a key, or limits without a property, mean nothing to the API.
  assert.equal(requestPath("/x", { sort: "", direction: "-", range: "", min: "1", max: "2" }), "/x");
  assert.equal(
    requestPath("/api/v2/properties/{key}", { key: "density", group_by: "", format: "csv" }),
    "/api/v2/properties/density?format=csv",
  );
  // A raw + would arrive as a blank and turn NH4+ into an unreadable formula.
  const equation = "NH4^+ + OH^- -> NH3 + H2O";
  const balance = requestPath("/api/v2/tools/balance", { equation });
  assert.ok(balance.includes("%2B"));
  assert.equal(new URL(balance, origin).searchParams.get("equation"), equation);
  assert.equal(new URL(requestPath("/x/{id}", { id: "a/b?c" }), origin).pathname, "/x/a%2Fb%3Fc");
});

test("snippets of a CSV request read text, not JSON", () => {
  const [, js, python] = requestSnippets(origin + "/api/v2/elements?format=csv&pageSize=5");
  assert.match(js.code, /await response\.text\(\)/);
  assert.match(python.code, /print\(response\.text\)/);
  assert.match(requestSnippets(origin + "/api/v2/elements")[1].code, /await response\.json\(\)/);
});

test("the pages list the routes, parameters and property keys of the contract", () => {
  assert.deepEqual(ROUTE_GROUPS.map((group) => group.tag), contract.tags.map((tag) => tag.name));
  for (const { tag, routes } of ROUTE_GROUPS) {
    const documented = Object.keys(contract.paths).filter((path) => contract.paths[path].get.tags[0] === tag);
    // Placeholders are Turkish on the page.
    const shape = (path) => path.replace(/\{[^}]+\}/g, "{}");
    assert.deepEqual(routes.map((route) => shape(route.path)).sort(), documented.map(shape).sort());
  }

  const keys = (properties) => properties.map((property) => property.key).sort();
  const { ElementProperty, CompoundProperty } = contract.components.schemas;
  assert.deepEqual(keys(ELEMENT_PROPERTIES), [...ElementProperty.enum].sort());
  assert.deepEqual(keys(COMPOUND_PROPERTIES), [...CompoundProperty.enum].sort());

  const described = new Set(QUERY_PARAMETERS.flatMap((row) => row.name.split(", ")));
  const documented = new Set(
    Object.keys(contract.paths).flatMap(queryNames).map((name) => name.replace(/^.+(_min|_max)$/, "<özellik>$1")),
  );
  assert.deepEqual([...described].sort(), [...documented].sort());
});

test("every example and builder form sends documented parameters", () => {
  const paths = SCIENCE_ENDPOINTS.map((endpoint) => endpoint.path);
  assert.equal(new Set(paths).size, paths.length);
  for (const section of ["examples", "lists", "analysis", "search", "tools"]) {
    assert.ok(examplesOf(section).length > 0 && examplesOf(section).every((example) => example.note), section);
  }
  for (const path of paths) {
    const url = new URL(path, origin);
    const template = templateOf(url.pathname);
    assert.ok(template, path);
    for (const name of url.searchParams.keys()) assert.ok(queryNames(template).includes(name), `${path}: ${name}`);
  }

  for (const form of REQUEST_FORMS) {
    const known = new Set([...contract.paths[form.path].get.parameters.map((item) => resolve(item).name), "direction", "range", "min", "max"]);
    for (const field of [...form.fields, ...(form.more ?? [])]) {
      assert.ok(known.has(field.name), `${form.id}: ${field.name}`);
      const allowed = contract.paths[form.path].get.parameters.map(resolve).find((item) => item.name === field.name)?.schema;
      const values = resolve(allowed?.items ?? allowed ?? {}).enum;
      if (values && field.options)
        for (const { value } of field.options) assert.ok(value === "" || values.includes(value), `${field.name}=${value}`);
    }
  }
});

test("all OpenAPI links resolve and public operations explain caching and throttling", () => {
  const ids = new Set();
  assert.deepEqual(contract.security, []);
  for (const [path, { get }] of Object.entries(contract.paths)) {
    assert.ok(get.operationId && !ids.has(get.operationId), path);
    ids.add(get.operationId);
    assert.equal(get.responses[429].$ref, "#/components/responses/RateLimited");
    assert.equal(get.responses[500].$ref, "#/components/responses/ServerError");
    // A random record differs on every request, so it is the one answer without a tag.
    const cacheable = !path.endsWith("/random");
    const sendsTag = get.parameters.some((item) => item.$ref === "#/components/parameters/IfNoneMatch");
    assert.deepEqual(
      [sendsTag, Boolean(get.responses[304]), Boolean(resolve(get.responses[200]).headers.ETag)],
      [cacheable, cacheable, cacheable],
      path,
    );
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

test("the site reads a whole list with one request", () => {
  const read = (path) => readFileSync(new URL(path, import.meta.url), "utf8");
  const pageSize = Number(/LIST_QUERY = "pageSize=(\d+)/.exec(read("../src/services/science.ts"))[1]);
  assert.ok(pageSize <= contract.components.parameters.PageSize.schema.maximum);
  for (const kind of ["elements", "compounds"]) {
    const records = JSON.parse(read(`../../science-service/Data/scientific-${kind}.json`));
    assert.ok(records.length <= pageSize, `${kind}: ${records.length} records need a second page`);
  }
});
