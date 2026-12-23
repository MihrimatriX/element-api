/** Digits, an optional fraction and the exponent JavaScript prints for very small or large numbers. */
const DECIMAL_TEXT = /^(\d+)(?:\.(\d+))?(?:e([+-]\d+))?$/;

/**
 * An exact, non-negative decimal: `digits` / 10^`scale`. KREDI and grams are never calculated with binary
 * floating point: as doubles 31.1169 × 0.7 × 65 falls just below the tie 1415.81895 and would be charged
 * 0.0001 KREDI too low. A JSON number is read through its shortest decimal text, which is what the sender wrote.
 */
export class Decimal {
  constructor(
    readonly digits: bigint,
    readonly scale: number,
  ) {}

  /** Reads a number or a NUMERIC text; null when it is not a non-negative decimal (missing, NaN, negative). */
  static parse(value: unknown): Decimal | null {
    const isReadable = typeof value === "number" || typeof value === "string";
    const match = isReadable ? DECIMAL_TEXT.exec(String(value)) : null;
    if (!match) return null;
    const [, whole, fraction = "", exponent = "0"] = match;
    const digits = BigInt(whole + fraction);
    const scale = fraction.length - Number(exponent);
    return scale >= 0
      ? new Decimal(digits, scale)
      : new Decimal(digits * 10n ** BigInt(-scale), 0);
  }

  get isPositive(): boolean {
    return this.digits > 0n;
  }

  times(other: Decimal): Decimal {
    return new Decimal(this.digits * other.digits, this.scale + other.scale);
  }

  /** This value as a whole number of 10^-`scale` steps, ties rounded up (HALF_UP, like the wallet's Money). */
  toUnits(scale: number): bigint {
    const numerator = this.digits * 10n ** BigInt(scale);
    const denominator = 10n ** BigInt(this.scale);
    return (2n * numerator + denominator) / (2n * denominator);
  }

  /** The nearest JSON number; exact again when the reader takes its decimal text. */
  toNumber(): number {
    return Number(this.digits) / 10 ** this.scale;
  }
}
