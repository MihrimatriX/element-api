import { randomUUID } from "node:crypto";
import { Grams, Kredi } from "../domain/amounts.js";
import { parseCustomerId, parseElementSymbol, parseOrderId } from "../domain/ids.js";
import type { OrderFacts } from "../domain/order.js";

/** The default of the CREDIT_LIMIT setting. */
export const CREDIT_LIMIT = Kredi.of(50_000);

export const newOrderId = () => parseOrderId(randomUUID())!;
export const newCustomerId = () => parseCustomerId(randomUUID())!;

/** The facts of a valid order of 1 g gold for 100 KREDI; a test names only what matters to it. */
export function orderFacts(overrides: Partial<OrderFacts> = {}): OrderFacts {
  return {
    id: newOrderId(),
    customerId: newCustomerId(),
    elementSymbol: parseElementSymbol("Au")!,
    quantity: Grams.of(1),
    totalPrice: Kredi.of(100),
    compoundSlug: null,
    compoundFormula: null,
    productLabel: "AU",
    placedAt: new Date(),
    ...overrides,
  };
}
