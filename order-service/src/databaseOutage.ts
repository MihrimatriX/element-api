import { setTimeout as delay } from "node:timers/promises";
import { logger } from "./observability.js";

/**
 * SQLSTATEs and Node socket codes of a database that is away: stopping (57P01, 57P02), starting (57P03), full
 * (53300), unreachable (class 08, the socket codes), or a stopped container whose name is gone from DNS. A wrong
 * password, a missing database, a deadlock or any other SQL error is not here: waiting does not fix those.
 */
const OUTAGE_CODES = new Set([
  "57P01", "57P02", "57P03", "53300",
  "ECONNREFUSED", "ECONNRESET", "ETIMEDOUT", "EPIPE", "EHOSTUNREACH", "ENETUNREACH", "EAI_AGAIN", "ENOTFOUND",
]);

/** The driver reports a connection that broke, or that did not come about in time, in words only. */
const OUTAGE_MESSAGE = /^Connection terminated|^timeout exceeded when trying to connect$|is not queryable$/;

/** Tells that PostgreSQL has not answered a statement in time, so its connection cannot be used any more. */
export function isAnswerOverdue(err: unknown): boolean {
  return err instanceof Error && err.message === "Query read timeout";
}

/**
 * Tells a database that is away from a request or a message that is wrong: the first passes by itself, the
 * second does not.
 */
export function isDatabaseOutage(err: unknown): boolean {
  if (!(err instanceof Error)) return false;
  const { code } = err as { code?: unknown };
  return (
    (typeof code === "string" && (OUTAGE_CODES.has(code) || code.startsWith("08"))) ||
    OUTAGE_MESSAGE.test(err.message) ||
    isAnswerOverdue(err) ||
    isDatabaseOutage(err.cause)
  );
}

/** Pause between two questions whether the database is back. */
const PROBE_DELAY_MS = 2_000;

/**
 * Lets everything that runs without a caller (start-up, saga messages, background jobs) sit out a time without
 * the database. All of it waits for one probe, so an outage costs one attempt every few seconds and two log
 * lines, however long it lasts and however much waits.
 */
export class DatabaseOutages {
  #isOver: Promise<void> | null = null;

  constructor(
    private readonly probe: () => Promise<unknown>,
    private readonly stopping: AbortSignal,
    private readonly probeDelayMs = PROBE_DELAY_MS,
  ) {}

  /**
   * Runs `work`, and again after every outage that broke it off, so the work must be safe to repeat. Every
   * other error is the caller's, and so is the outage once the service stops.
   */
  async outlast<T>(work: () => Promise<T>): Promise<T> {
    for (;;) {
      try {
        return await work();
      } catch (err) {
        if (!isDatabaseOutage(err)) throw err;
        this.#isOver ??= this.#wait(err).finally(() => (this.#isOver = null));
        await this.#isOver;
        if (this.stopping.aborted) throw err;
      }
    }
  }

  async #wait(err: unknown): Promise<void> {
    logger.error({ err }, "PostgreSQL is away; waiting for it");
    const since = Date.now();
    do {
      await delay(this.probeDelayMs, undefined, { signal: this.stopping }).catch(() => {});
      if (this.stopping.aborted) return;
    } while (await this.#isAway());
    logger.info({ seconds: Math.round((Date.now() - since) / 1000) }, "PostgreSQL is back");
  }

  /** Any other error is an answer too: the waiting work runs into it and reports it. */
  async #isAway(): Promise<boolean> {
    try {
      await this.probe();
      return false;
    } catch (err) {
      return isDatabaseOutage(err);
    }
  }
}
