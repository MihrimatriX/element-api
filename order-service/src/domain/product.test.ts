import assert from "node:assert/strict";
import { describe, it } from "node:test";
import { Decimal } from "./decimal.js";
import { parseCompoundSlug, parseElementSymbol } from "./ids.js";
import { compoundOf, pureElement, requestedCompound } from "./product.js";

const iron = parseElementSymbol("Fe")!;
const slug = (text: string) => parseCompoundSlug(text)!;

describe("requestedCompound", () => {
  it("takes every spelling of the pure element as no compound", () => {
    for (const alias of [null, slug("elemental"), slug("fe"), slug("elemental-fe")]) {
      assert.equal(requestedCompound(alias, iron), null, String(alias));
    }
  });

  it("keeps a compound, also when it only looks like another element's alias", () => {
    for (const compound of ["steel", "au", "elemental-au"]) {
      assert.equal(requestedCompound(slug(compound), iron), compound);
    }
  });
});

describe("the product an order buys", () => {
  const steel = { slug: "steel", formula: "Fe-C", parentSymbol: "Fe", priceMult: new Decimal(118n, 2) };

  it("is the element at its own ask when no compound is asked for", () => {
    assert.deepEqual(pureElement(iron), { compound: null, priceMult: new Decimal(1n, 0), label: "FE" });
  });

  it("is a compound only of its own parent element", () => {
    assert.deepEqual(compoundOf(iron, steel), { compound: steel, priceMult: steel.priceMult, label: "Fe-C · FE" });
    assert.equal(compoundOf(parseElementSymbol("H")!, steel), null);
    assert.equal(compoundOf(iron, { ...steel, parentSymbol: "" }), null);
  });
});
