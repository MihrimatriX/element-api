import { randomUUID } from "node:crypto";
import { Kredi, type Grams } from "../domain/amounts.js";
import type { Decimal } from "../domain/decimal.js";
import { parseOrderId, type CompoundSlug, type CustomerId, type ElementSymbol, type OrderId } from "../domain/ids.js";
import { isOrderTotalAllowed, Order } from "../domain/order.js";
import { compoundOf, pureElement, requestedCompound, type Product } from "../domain/product.js";
import type { Market, OrderStore, Quote, Wallets } from "./ports.js";

/** A customer's buy order. The idempotency key becomes the order id, so a retried request finds its own order. */
export interface PlaceOrderCommand {
  readonly idempotencyKey: OrderId | null;
  readonly customerId: CustomerId;
  readonly elementSymbol: ElementSymbol;
  readonly quantity: Grams;
  readonly compoundSlug: CompoundSlug | null;
}

/** Everything that can come of a command; only "accepted" stored something. */
export type PlaceOrderOutcome =
  | { readonly kind: "accepted"; readonly order: Order; readonly quote: Quote; readonly priceMult: Decimal }
  | { readonly kind: "replayed"; readonly order: Order }
  | { readonly kind: "key-reused" }
  | { readonly kind: "market-unavailable" }
  | { readonly kind: "no-market-price" }
  | { readonly kind: "insufficient-stock"; readonly available: Grams }
  | { readonly kind: "unknown-compound" }
  | { readonly kind: "total-not-allowed"; readonly limit: Kredi }
  | { readonly kind: "insufficient-credits"; readonly balance: Kredi; readonly required: Kredi };

/**
 * Use case: price a buy order, check it and store it, which starts the saga. Every question to another
 * service is asked before the transaction. The stock and balance answers only save the customer a failed
 * order: inventory and wallet decide for real when the saga reserves and charges.
 */
export class PlaceOrder {
  constructor(
    private readonly orders: OrderStore,
    private readonly market: Market,
    private readonly wallets: Wallets,
    private readonly creditLimit: Kredi,
    private readonly now: () => Date = () => new Date(),
  ) {}

  async execute(command: PlaceOrderCommand): Promise<PlaceOrderOutcome> {
    const { customerId, elementSymbol, quantity, idempotencyKey } = command;
    const compoundSlug = requestedCompound(command.compoundSlug, elementSymbol);
    const request = { ...command, compoundSlug };
    const id = idempotencyKey ?? parseOrderId(randomUUID())!;

    // The own store first. A repeat must not depend on the other services being up, and while the store is
    // away an order cannot be kept, so there is no point in waiting for their answers either.
    const existing = await this.orders.find(id);
    if (existing) return replay(existing, request);

    const [quote, product] = await Promise.all([
      this.market.quote(elementSymbol),
      this.#product(elementSymbol, compoundSlug),
    ]);
    if (quote === "unavailable") return { kind: "market-unavailable" };
    if (quote === "no-price") return { kind: "no-market-price" };
    if (quantity.isGreaterThan(quote.available)) {
      return { kind: "insufficient-stock", available: quote.available };
    }
    if (product === "unavailable") return { kind: "market-unavailable" };
    if (!product) return { kind: "unknown-compound" };

    const totalPrice = Kredi.forLine(quote.ask, product.priceMult, quantity);
    if (!isOrderTotalAllowed(totalPrice, this.creditLimit)) {
      return { kind: "total-not-allowed", limit: this.creditLimit };
    }

    // An unknown balance does not stop the order: the payment step has the last word.
    const balance = await this.wallets.balanceOf(customerId);
    if (balance && totalPrice.isGreaterThan(balance)) {
      return { kind: "insufficient-credits", balance, required: totalPrice };
    }

    const order = Order.place(
      {
        id,
        customerId,
        elementSymbol,
        quantity,
        totalPrice,
        compoundSlug: product.compound?.slug ?? null,
        compoundFormula: product.compound?.formula ?? null,
        productLabel: product.label,
        placedAt: this.now(),
      },
      this.creditLimit,
    );
    const isStored = await this.orders.inTransaction((unit) => unit.add(order));
    if (isStored) return { kind: "accepted", order, quote, priceMult: product.priceMult };

    // A concurrent request with the same key stored its order first: answer like any other repeat.
    const winner = await this.orders.find(id);
    if (!winner) throw new Error(`Order ${id} was erased while it was being repeated.`);
    return replay(winner, request);
  }

  async #product(symbol: ElementSymbol, slug: CompoundSlug | null): Promise<Product | null | "unavailable"> {
    if (!slug) return pureElement(symbol);
    const compound = await this.market.compound(slug);
    if (compound === "unavailable") return compound;
    return compound === "unknown" ? null : compoundOf(symbol, compound);
  }
}

/** A reused key answers with the order it made, unless it is now used to ask for something else. */
function replay(existing: Order, request: PlaceOrderCommand): PlaceOrderOutcome {
  const { facts } = existing;
  const isSameRequest =
    facts.customerId === request.customerId &&
    facts.elementSymbol === request.elementSymbol &&
    facts.quantity.equals(request.quantity) &&
    facts.compoundSlug === request.compoundSlug;
  return isSameRequest ? { kind: "replayed", order: existing } : { kind: "key-reused" };
}
