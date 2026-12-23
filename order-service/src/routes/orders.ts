import type { Response, Router } from "express";
import type { OrderQueries } from "../application/orderQueries.js";
import type { OrderSaga } from "../application/orderSaga.js";
import type { PlaceOrder } from "../application/placeOrder.js";
import { parseOrderId } from "../domain/ids.js";
import type { Order } from "../domain/order.js";
import { asyncRouter, problem, temporarilyUnavailable } from "../http.js";
import { customerOf, requireCustomer } from "../httpAuth.js";
import { createOrderBodySchema } from "../schemas.js";

/** Page size of GET /search when the caller does not ask for one, and the largest one it may ask for. */
const DEFAULT_PAGE_SIZE = 20;
const MAX_PAGE_SIZE = 100;
/** Highest page number accepted by GET /search. */
const MAX_SEARCH_PAGE = 1_000_000;
/** Longest free-text term accepted by GET /search. */
const MAX_SEARCH_QUERY_LENGTH = 64;

/** The use cases behind the order endpoints. */
export interface OrderUseCases {
  readonly placeOrder: PlaceOrder;
  readonly orderSaga: OrderSaga;
  readonly orderQueries: OrderQueries;
}

/** An optional query value as an integer from 1 to `max`: `fallback` when it is absent, null when it is invalid. */
function intInRange(value: unknown, fallback: number, max: number): number | null {
  if (value == null) return fallback;
  const number = Number(value);
  return Number.isSafeInteger(number) && number >= 1 && number <= max ? number : null;
}

function stringOrUndefined(value: unknown): string | undefined {
  return typeof value === "string" ? value : undefined;
}

/** The public order JSON. */
function orderJson(order: Order) {
  const { facts } = order;
  const grams = facts.quantity.toNumber();
  return {
    id: facts.id,
    customerId: facts.customerId,
    elementSymbol: facts.elementSymbol,
    quantity: grams,
    totalPrice: facts.totalPrice.toNumber(),
    status: order.status,
    trackingNumber: order.trackingNumber,
    compoundSlug: facts.compoundSlug,
    compoundFormula: facts.compoundFormula,
    // Orders from before product_label existed get a label built from formula or symbol.
    productLabel: facts.productLabel || `${facts.compoundFormula || facts.elementSymbol} · ${grams} g`,
    createdAt: facts.placedAt,
  };
}

const orderNotFound = (res: Response) => problem(res, 404, "Order not found");

/**
 * Customer order endpoints, mounted at /api/v1/orders behind the gateway. Each handler reads the request,
 * calls one use case and translates its outcome into a status code; none of them decides about an order.
 */
export function createOrdersRouter(useCases: OrderUseCases, internalApiKey: string): Router {
  const { placeOrder, orderSaga, orderQueries } = useCases;
  const router = asyncRouter();
  router.use(requireCustomer(internalApiKey));

  /** POST / — buys an element or a compound. 202 means accepted: reservation, payment and shipment follow. */
  router.post("/", async (req, res) => {
    const parsed = createOrderBodySchema.safeParse(req.body ?? {});
    if (!parsed.success) {
      return problem(
        res,
        400,
        "Valid elementSymbol and numeric quantity (0.0001–1000000 g, at most 4 decimals) are required.",
      );
    }
    const keyHeader = req.header("Idempotency-Key");
    const idempotencyKey = parseOrderId(keyHeader);
    if (keyHeader && !idempotencyKey) {
      return problem(res, 400, "Idempotency-Key must be a UUID.");
    }

    const { elementSymbol, quantity, compoundSlug = null } = parsed.data;
    const outcome = await placeOrder.execute({
      idempotencyKey,
      customerId: customerOf(res),
      elementSymbol,
      quantity,
      compoundSlug,
    });
    switch (outcome.kind) {
      case "accepted": {
        const { trackingNumber: _, ...order } = orderJson(outcome.order);
        return res.status(202).json({
          ...order,
          ask: outcome.quote.ask.toNumber(),
          last: outcome.quote.last.toNumber(),
          priceMult: outcome.priceMult.toNumber(),
        });
      }
      case "replayed":
        return res.status(200).json(orderJson(outcome.order));
      case "key-reused":
        return problem(res, 409, "Idempotency-Key was already used for a different order.");
      case "market-unavailable":
        return temporarilyUnavailable(res);
      case "no-market-price":
        return problem(res, 400, `Could not determine market price for '${req.body.elementSymbol}'.`);
      case "insufficient-stock":
        return problem(res, 409, "Insufficient stock.", { availableStock: outcome.available.toNumber() });
      case "unknown-compound":
        return problem(res, 400, `Unknown compound '${compoundSlug}' for '${req.body.elementSymbol}'.`);
      case "total-not-allowed":
        return problem(res, 400, `Order total must be between 0.0001 and ${outcome.limit.toNumber()} credits.`);
      case "insufficient-credits":
        return problem(res, 402, "Insufficient credits", {
          reason: "INSUFFICIENT_ELX",
          balanceElx: outcome.balance.toNumber(),
          requiredElx: outcome.required.toNumber(),
        });
      default:
        return outcome satisfies never;
    }
  });

  /** GET /search — filters and pages the caller's orders (status, elementSymbol, free text q of at most 64 characters). */
  router.get("/search", async (req, res) => {
    const { status, elementSymbol, q } = req.query;
    if (typeof q === "string" && q.length > MAX_SEARCH_QUERY_LENGTH) {
      return problem(res, 400, "q must be at most 64 characters.");
    }
    const page = intInRange(req.query.page, 1, MAX_SEARCH_PAGE);
    const pageSize = intInRange(req.query.pageSize, DEFAULT_PAGE_SIZE, MAX_PAGE_SIZE);
    if (page === null || pageSize === null) {
      return problem(res, 400, "page and pageSize must be positive integers; pageSize is at most 100.");
    }

    const result = await orderQueries.search({
      customerId: customerOf(res),
      status: stringOrUndefined(status),
      elementSymbol: stringOrUndefined(elementSymbol),
      text: stringOrUndefined(q),
      page,
      pageSize,
    });
    return res.json({ count: result.total, page, pageSize, results: result.orders.map(orderJson) });
  });

  /** GET /stats — the caller's order counts per status and total spent. */
  router.get("/stats", async (_req, res) => {
    const stats = await orderQueries.stats(customerOf(res));
    return res.json({ ...stats, totalSpent: stats.totalSpent.toNumber() });
  });

  /** GET /:id — one of the caller's orders; other customers' orders are reported as not found. */
  router.get("/:id", async (req, res) => {
    const orderId = parseOrderId(req.params.id);
    const order = orderId && (await orderQueries.find(orderId, customerOf(res)));
    return order ? res.json(orderJson(order)) : orderNotFound(res);
  });

  /**
   * POST /:id/cancel — the caller gives up an order that has not been handed to shipping yet. The order
   * fails with "Cancelled by customer"; releasing the stock and refunding the payment follow asynchronously,
   * like after any other failure. 200 with the order, also when it had failed before (a retry is safe);
   * 409 once it is shipping or delivered; 404 for an unknown order or somebody else's.
   */
  router.post("/:id/cancel", async (req, res) => {
    const orderId = parseOrderId(req.params.id);
    if (!orderId) return orderNotFound(res);
    const result = await orderSaga.cancel(orderId, customerOf(res));
    switch (result.outcome) {
      case "cancelled":
      case "already-failed":
        return res.json(orderJson(result.order));
      case "too-late":
        return problem(res, 409, "Order can no longer be cancelled.", {
          reason: "ORDER_NOT_CANCELLABLE",
          orderStatus: result.order.status,
        });
      case "not-found":
        return orderNotFound(res);
      default:
        return result satisfies never;
    }
  });

  /** GET / — the caller's 100 most recent orders, newest first (older ones via /search). */
  router.get("/", async (_req, res) => {
    const orders = await orderQueries.recent(customerOf(res));
    return res.json(orders.map(orderJson));
  });

  return router;
}
