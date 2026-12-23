import { z } from "zod";
import { parseCompoundSlug, parseElementSymbol } from "./domain/ids.js";
import { parseOrderQuantity } from "./domain/order.js";

/** Turns a domain parser (value or null) into a Zod field, so what a valid value is stays in the domain. */
function parsedBy<T>(parse: (value: unknown) => T | null, message: string) {
  return z.any().transform((value, ctx): T => {
    const parsed = parse(value);
    if (parsed === null) {
      ctx.addIssue({ code: "custom", message });
      return z.NEVER;
    }
    return parsed;
  });
}

/** Validates the POST /api/v1/orders body and returns it in the domain's types. */
export const createOrderBodySchema = z.object({
  elementSymbol: parsedBy(parseElementSymbol, "elementSymbol must be 1–3 letters"),
  quantity: parsedBy(parseOrderQuantity, "quantity must be 0.0001–1000000 g with at most 4 decimal places"),
  compoundSlug: parsedBy(parseCompoundSlug, "compoundSlug must be a slug").nullish(),
});
