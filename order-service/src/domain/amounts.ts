import { Decimal } from "./decimal.js";

/** Decimal places of every stored amount: the NUMERIC(18,4) columns of this service, wallet and inventory. */
const SCALE = 4;

/** What the two amounts share: a non-negative whole number of ten-thousandths, equal when their values are. */
abstract class Amount {
  protected constructor(readonly units: bigint) {}

  get isPositive(): boolean {
    return this.units > 0n;
  }

  equals(other: this): boolean {
    return this.units === other.units;
  }

  isGreaterThan(other: this): boolean {
    return this.units > other.units;
  }

  toDecimal(): Decimal {
    return new Decimal(this.units, SCALE);
  }

  /** For JSON bodies and events. */
  toNumber(): number {
    return this.toDecimal().toNumber();
  }

  /** For NUMERIC columns: always four decimals, never through a floating-point number. */
  toString(): string {
    const digits = this.units.toString().padStart(SCALE + 1, "0");
    return `${digits.slice(0, -SCALE)}.${digits.slice(-SCALE)}`;
  }
}

/** Reads any accepted spelling into ten-thousandths; throws on what is not a non-negative decimal. */
function unitsOf(value: Decimal | number | string): bigint {
  const decimal = value instanceof Decimal ? value : Decimal.parse(value);
  if (!decimal) throw new RangeError(`Not a non-negative decimal: ${value}`);
  return decimal.toUnits(SCALE);
}

/** A mass in grams. The private field keeps TypeScript from accepting Kredi in its place. */
export class Grams extends Amount {
  private readonly unit = "g";

  static readonly ZERO = new Grams(0n);

  static of(value: Decimal | number | string): Grams {
    return new Grams(unitsOf(value));
  }
}

/** An amount of KREDI, the platform's play money. */
export class Kredi extends Amount {
  private readonly unit = "KREDI";

  static readonly ZERO = new Kredi(0n);

  static of(value: Decimal | number | string): Kredi {
    return new Kredi(unitsOf(value));
  }

  /**
   * Price of one order line: the element's ask per gram × the product's multiplier × grams, rounded once at
   * the end (HALF_UP). The unit price keeps its full precision, so a cheap product is not over- or undercharged.
   */
  static forLine(ask: Decimal, priceMult: Decimal, grams: Grams): Kredi {
    return Kredi.of(ask.times(priceMult).times(grams.toDecimal()));
  }

  plus(other: Kredi): Kredi {
    return new Kredi(this.units + other.units);
  }
}
