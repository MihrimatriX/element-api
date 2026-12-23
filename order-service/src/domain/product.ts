import { Decimal } from "./decimal.js";
import type { CompoundSlug, ElementSymbol } from "./ids.js";

/** The slug other services use for "the pure element, no compound". */
export const ELEMENTAL_SLUG = "elemental";

/** A compound as compound-service sells it; priceMult is relative to the ask of its parent element. */
export interface Compound {
  readonly slug: string;
  readonly formula: string;
  readonly parentSymbol: string;
  readonly priceMult: Decimal;
}

/** What an order buys: the element itself (compound null) or one of its compounds. */
export interface Product {
  readonly compound: Compound | null;
  readonly priceMult: Decimal;
  readonly label: string;
}

/**
 * The compound a request asks for, or null for the pure element. "elemental", the bare symbol ("fe") and
 * "elemental-fe" all name the element, so repeating an order with another spelling is still the same order.
 */
export function requestedCompound(
  slug: CompoundSlug | null,
  symbol: ElementSymbol,
): CompoundSlug | null {
  const lowerSymbol = symbol.toLowerCase();
  const elementAliases: string[] = [ELEMENTAL_SLUG, lowerSymbol, `elemental-${lowerSymbol}`];
  return slug === null || elementAliases.includes(slug) ? null : slug;
}

/** The element itself, sold at its own ask. */
export function pureElement(symbol: ElementSymbol): Product {
  return { compound: null, priceMult: new Decimal(1n, 0), label: symbol };
}

/**
 * The compound as a product of `symbol`, or null when it belongs to another element or to none: its price is
 * a multiple of the parent's ask, so an expensive compound must not be bought at a cheap element's price.
 */
export function compoundOf(symbol: ElementSymbol, compound: Compound): Product | null {
  if (compound.parentSymbol.toUpperCase() !== symbol) return null;
  return { compound, priceMult: compound.priceMult, label: `${compound.formula} · ${symbol}` };
}
