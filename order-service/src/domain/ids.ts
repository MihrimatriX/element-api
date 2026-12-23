declare const brand: unique symbol;
/** A string that went through its parse function, so an order id cannot be passed where a customer id belongs. */
type Branded<Name extends string> = string & { readonly [brand]: Name };

export type OrderId = Branded<"OrderId">;
export type CustomerId = Branded<"CustomerId">;
/** Upper case, 1–3 letters: "AU". */
export type ElementSymbol = Branded<"ElementSymbol">;
/** Lower case slug of compound-service: "auric-chloride". */
export type CompoundSlug = Branded<"CompoundSlug">;

const UUID_PATTERN =
  /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const SYMBOL_PATTERN = /^[a-z]{1,3}$/i;
const SLUG_PATTERN = /^[a-z0-9-]{1,64}$/;

/** True for a UUID text of any version. */
export function isUuid(value: unknown): value is string {
  return typeof value === "string" && UUID_PATTERN.test(value);
}

// Ids are kept in the lower-case form PostgreSQL prints, so comparing two of them in code is exact.

export function parseOrderId(value: unknown): OrderId | null {
  return isUuid(value) ? (value.toLowerCase() as OrderId) : null;
}

export function parseCustomerId(value: unknown): CustomerId | null {
  return isUuid(value) ? (value.toLowerCase() as CustomerId) : null;
}

export function parseElementSymbol(value: unknown): ElementSymbol | null {
  const isSymbol = typeof value === "string" && SYMBOL_PATTERN.test(value);
  return isSymbol ? (value.toUpperCase() as ElementSymbol) : null;
}

export function parseCompoundSlug(value: unknown): CompoundSlug | null {
  const isSlug = typeof value === "string" && SLUG_PATTERN.test(value);
  return isSlug ? (value as CompoundSlug) : null;
}
