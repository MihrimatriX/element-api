import pg from "pg";
import { isAnswerOverdue } from "../databaseOutage.js";
import { logger } from "../observability.js";

/**
 * Longest wait for a connection. The driver has no limit of its own, and the name of a stopped container alone
 * takes up to 10 s to look up; a request that needs the database is answered within 5 s either way.
 */
const CONNECT_TIMEOUT_MS = 4_000;

/**
 * Longest wait for the answer to one statement. A stopped database closes its connections; a frozen one, or one
 * behind a broken network, keeps them open and says nothing, and the driver would listen for ever.
 */
const ANSWER_TIMEOUT_MS = 4_000;

/** For the schema upgrade: an index over many orders, or the turn of another instance, may take minutes. */
export const SCHEMA_ANSWER_TIMEOUT_MS = 300_000;

/** The service's PostgreSQL connection pool. It outlives its connections: a lost one is replaced when needed. */
export function createPool(
  connectionString: string,
  { connectTimeoutMs = CONNECT_TIMEOUT_MS, answerTimeoutMs = ANSWER_TIMEOUT_MS } = {},
): pg.Pool {
  const pool = new pg.Pool({
    connectionString,
    connectionTimeoutMillis: connectTimeoutMs,
    query_timeout: answerTimeoutMs,
  });
  // An "error" event nobody listens to ends the process. Nothing is lost with an idle connection.
  pool.on("error", ({ message }) => logger.warn({ reason: message }, "PostgreSQL closed an idle connection"));
  // While a connection is in use the pool does not listen; its user hears of the loss from its next query.
  pool.on("connect", (client) => client.on("error", () => {}));
  return pool;
}

/**
 * Runs `work` as one transaction on one pooled client: COMMIT when it returns, ROLLBACK when it throws.
 * Isolation is PostgreSQL's default READ COMMITTED: every use case locks its order row first, and each
 * later statement then sees what the previous owner of the lock committed.
 */
export async function inTransaction<T>(
  pool: pg.Pool,
  work: (client: pg.PoolClient) => Promise<T>,
): Promise<T> {
  const client = await pool.connect();
  let isBroken = false;
  try {
    await client.query("BEGIN");
    const result = await work(client);
    await client.query("COMMIT");
    return result;
  } catch (err) {
    // The connection may be what failed. The caller needs the first error, and the pool must not reuse the client.
    // One that still owes an answer is not asked again: PostgreSQL rolls back when it is closed.
    isBroken = isAnswerOverdue(err);
    if (!isBroken) {
      await client.query("ROLLBACK").catch(() => {
        isBroken = true;
      });
    }
    throw err;
  } finally {
    client.release(isBroken);
  }
}
