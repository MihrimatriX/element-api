import { timingSafeEqual } from "node:crypto";
import type { Request, RequestHandler, Response } from "express";
import { parseCustomerId, type CustomerId } from "./domain/ids.js";
import { problem } from "./http.js";

/** Constant-time key comparison; empty or different-length keys fail without an early string compare. */
export function keysMatch(
  provided: string | undefined,
  expected: string,
): boolean {
  if (!provided || !expected) return false;
  const providedBytes = Buffer.from(provided);
  const expectedBytes = Buffer.from(expected);
  if (providedBytes.length !== expectedBytes.length) return false;
  return timingSafeEqual(providedBytes, expectedBytes);
}

/**
 * Guards the customer endpoints: a request must carry the shared INTERNAL_API_KEY (added by the gateway) and
 * a valid X-User-Id, otherwise it ends here with a 401 problem+json. The handlers read the caller with customerOf.
 */
export function requireCustomer(internalApiKey: string): RequestHandler {
  return (req, res, next) => {
    if (!keysMatch(req.header("INTERNAL_API_KEY"), internalApiKey)) {
      problem(res, 401, "Unauthorized");
      return;
    }
    const customerId = parseCustomerId(req.header("X-User-Id")?.trim());
    if (!customerId) {
      problem(res, 401, "X-User-Id header required");
      return;
    }
    res.locals.customerId = customerId;
    next();
  };
}

/** The caller of a request that passed requireCustomer. */
export function customerOf(res: Response): CustomerId {
  return res.locals.customerId as CustomerId;
}
