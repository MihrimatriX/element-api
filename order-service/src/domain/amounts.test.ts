import assert from "node:assert/strict";
import { describe, it } from "node:test";
import { Grams, Kredi } from "./amounts.js";
import { Decimal } from "./decimal.js";

const decimal = (value: number | string) => Decimal.parse(value)!;
const line = (ask: number, priceMult: number, grams: number) =>
  Kredi.forLine(decimal(ask), decimal(priceMult), Grams.of(grams)).toNumber();

describe("Kredi.forLine", () => {
  it("is ask × multiplier × grams", () => {
    assert.equal(line(100, 1, 10), 1000);
    assert.equal(line(75.25, 1.45, 10), 1091.125);
    assert.equal(line(100, 1.18, 50), 5900);
    assert.equal(line(100, 0, 10), 0);
  });

  it("rounds a tie up in every case where doubles fell just below it", () => {
    // Each exact product ends in 5 at the fifth decimal; Math.round(ask * mult * grams * 1e4) lost the tie.
    for (const [ask, priceMult, grams, exact] of [
      [31.1169, 0.7, 65, 1415.819],
      [120.8577, 0.18, 25, 543.8597],
      [2.9145, 0.1, 161, 46.9235],
      [40.7073, 0.7, 105, 2991.9866],
      [101.8529, 0.3, 105, 3208.3664],
    ]) {
      assert.equal(line(ask, priceMult, grams), exact, `${ask} × ${priceMult} × ${grams}`);
    }
  });

  it("rounds once, at the end, so a tiny unit price is not rounded away or up first", () => {
    assert.equal(line(0.001676, 1, 10_000), 16.76);
    assert.equal(line(0.00004, 1, 1), 0);
    assert.equal(line(0.00005, 1, 1), 0.0001);
  });
});

describe("Kredi and Grams", () => {
  it("are equal when their values are, however they were written", () => {
    assert.ok(Grams.of(0.3).equals(Grams.of("0.3000")));
    assert.ok(Grams.of(0.1 + 0.2).equals(Grams.of(0.3)));
    assert.ok(!Grams.of(0.3).equals(Grams.of(0.3001)));
  });

  it("compare exactly at the last decimal", () => {
    assert.ok(Kredi.of(50_000.0001).isGreaterThan(Kredi.of(50_000)));
    assert.ok(!Kredi.of("50000.0000").isGreaterThan(Kredi.of(50_000)));
  });

  it("add without drifting", () => {
    let sum = Kredi.ZERO;
    for (let i = 0; i < 100_000; i++) sum = sum.plus(Kredi.of(0.1));
    assert.equal(sum.toNumber(), 10_000);
  });

  it("reach the database as four-decimal text and JSON as the same number", () => {
    for (const [value, text] of [[0, "0.0000"], [0.0001, "0.0001"], [2.5, "2.5000"], [120.1234, "120.1234"], [1e6, "1000000.0000"]] as const) {
      assert.equal(String(Kredi.of(value)), text);
      assert.equal(Kredi.of(text).toNumber(), value);
    }
  });

  it("cannot be negative, missing or not a number", () => {
    for (const bad of [-1, Number.NaN, Number.POSITIVE_INFINITY, "", "abc", "-0.5"]) {
      assert.throws(() => Grams.of(bad), RangeError, String(bad));
    }
  });
});

describe("Decimal.parse", () => {
  it("reads what a JSON number was written as, exponents included", () => {
    assert.deepEqual(decimal(1e-7), new Decimal(1n, 7));
    assert.deepEqual(decimal(1.5e-7), new Decimal(15n, 8));
    assert.deepEqual(decimal(1e21), new Decimal(10n ** 21n, 0));
    assert.equal(decimal(31.1169).toNumber(), 31.1169);
  });

  it("is null for what a sibling service should not have sent", () => {
    for (const bad of [undefined, null, {}, true, "", "1,5", -1, Number.NaN]) {
      assert.equal(Decimal.parse(bad), null, String(bad));
    }
  });
});
