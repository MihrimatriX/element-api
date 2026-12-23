import type { OrderSaga } from "../application/orderSaga.js";
import { isDatabaseOutage } from "../databaseOutage.js";
import { logger } from "../observability.js";

/**
 * Fails every order whose saga is overdue, each in its own transaction. An error is logged and not thrown,
 * so one broken order does not stop the sweep; a database that is away does. Returns how many orders it failed.
 */
export async function sweepOverdueSagas(saga: OrderSaga): Promise<number> {
  let failed = 0;
  for (const overdue of await saga.findOverdue()) {
    try {
      if (!(await saga.expire(overdue))) continue;
      failed++;
      logger.warn(overdue, "Saga timed out; order failed");
    } catch (err) {
      if (isDatabaseOutage(err)) throw err;
      logger.error({ err, ...overdue }, "Saga timeout sweep failed for an order");
    }
  }
  return failed;
}

/** A sweep that comes this much late was held up: the database or the broker was away, or the machine slept. */
const HELD_UP_MS = 10_000;

/** Sweeps the overdue sagas, and keeps a time in which no answer could reach an order from counting against it. */
export class TimeoutSweeper {
  #lastSweep: number;

  constructor(
    private readonly saga: OrderSaga,
    private readonly sweepMs: number,
    private readonly now: () => number = Date.now,
  ) {
    this.#lastSweep = now();
  }

  /**
   * One sweep. After a gap the answers may still wait in the queue, or the services that give them were held up
   * too, so every waiting order first gets its full time again instead of being failed at once.
   */
  async run(): Promise<void> {
    if (this.now() - this.#lastSweep > this.sweepMs + HELD_UP_MS) {
      const orders = await this.saga.restartDeadlines();
      logger.warn({ orders }, "The timeout sweep was held up; waiting orders get their full time again");
    }
    await sweepOverdueSagas(this.saga);
    this.#lastSweep = this.now();
  }
}
