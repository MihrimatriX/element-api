import type { OrderSaga } from "../application/orderSaga.js";
import { logger } from "../observability.js";

/** One round of erasing what deleted accounts have left behind; the log names no account, only the number of orders. */
export async function eraseDeletedAccounts(saga: OrderSaga): Promise<void> {
  const erased = await saga.eraseDeletedAccounts();
  if (erased > 0) logger.info({ erased }, "Erased orders of deleted accounts");
}
