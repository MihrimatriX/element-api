import { logger } from "./observability.js";

/** A background job that runs until it is stopped. */
export interface Poller {
  /** Starts no new run and waits for the one that is on, so its connections can be closed afterwards. */
  stop(): Promise<void>;
}

/**
 * Runs a background job every `intervalMs`. A tick is skipped while the previous one still works, and a
 * failure is logged and tried again on the next tick.
 */
export function startPolling(name: string, intervalMs: number, job: () => Promise<void>): Poller {
  let current: Promise<void> | null = null;
  const run = async () => {
    try {
      await job();
    } catch (err) {
      logger.error({ err }, `${name} failed`);
    } finally {
      current = null;
    }
  };
  const timer = setInterval(() => {
    current ??= run();
  }, intervalMs);
  return {
    async stop() {
      clearInterval(timer);
      await current;
    },
  };
}
