import { execFile } from "node:child_process";
import { randomUUID } from "node:crypto";
import { setTimeout as delay } from "node:timers/promises";
import { promisify } from "node:util";
import pg from "pg";

const run = promisify(execFile);

/** Long enough that no test order times out by itself. */
export const SAGA_TIMEOUTS = { Submitted: 120, StockReserved: 120, Shipping: 180 } as const;

/** Same major version as the platform's docker-compose.yml. */
const IMAGE = "postgres:16-alpine";
const STARTUP_TIMEOUT_MS = 60_000;
/** The container ends itself after this long, so a killed test run leaves nothing behind. */
const CONTAINER_LIFETIME_SECONDS = "600";

/** A private schema on a real PostgreSQL; `close` drops it, or removes the container started for it. */
export interface TestDatabase {
  /** Connects into the private schema. */
  readonly url: string;
  close(): Promise<void>;
}

/**
 * A real PostgreSQL for transaction tests: the local server in DATABASE_URL when it is set (each run works in
 * its own schema and drops it), otherwise a throwaway Docker container. Null when there is neither, so
 * the tests skip instead of fail on a machine without Docker (ADR 0003).
 */
export async function startTestDatabase(): Promise<TestDatabase | null> {
  const configured = process.env.DATABASE_URL;
  if (configured) return openSchema(configured, async () => {});
  if (!(await isDockerRunning())) return null;

  const { stdout } = await run("docker", [
    "run", "-d", "--rm",
    "-e", "POSTGRES_PASSWORD=postgres",
    "-p", "127.0.0.1::5432",
    "--tmpfs", "/var/lib/postgresql/data",
    "--entrypoint", "timeout",
    IMAGE, CONTAINER_LIFETIME_SECONDS, "docker-entrypoint.sh", "postgres", "-c", "fsync=off",
  ]);
  const container = stdout.trim();
  const remove = async () => {
    await run("docker", ["rm", "-f", container]);
  };
  try {
    const mapped = await run("docker", ["port", container, "5432/tcp"]);
    const port = mapped.stdout.trim().split(":").pop();
    const url = `postgres://postgres:postgres@127.0.0.1:${port}/postgres`;
    await waitUntilReady(url);
    return await openSchema(url, remove);
  } catch (err) {
    await remove();
    throw err;
  }
}

async function isDockerRunning(): Promise<boolean> {
  try {
    await run("docker", ["version", "--format", "{{.Server.Version}}"]);
    return true;
  } catch {
    return false;
  }
}

async function waitUntilReady(url: string): Promise<void> {
  const deadline = Date.now() + STARTUP_TIMEOUT_MS;
  for (;;) {
    const client = new pg.Client({ connectionString: url });
    client.on("error", () => {});
    try {
      await client.connect();
      await client.query("SELECT 1");
      await client.end();
      return;
    } catch (err) {
      if (Date.now() > deadline) throw err;
      await delay(200);
    }
  }
}

async function openSchema(serverUrl: string, stopServer: () => Promise<void>): Promise<TestDatabase> {
  const url = new URL(serverUrl);
  if (!["localhost", "127.0.0.1"].includes(url.hostname)) {
    throw new Error("Transaction tests run against a local database only.");
  }
  const schema = `order_test_${randomUUID().replaceAll("-", "")}`;
  const admin = new pg.Pool({ connectionString: url.href, max: 1 });
  await admin.query(`CREATE SCHEMA ${schema}`);
  url.searchParams.set("options", `-c search_path=${schema}`);
  url.searchParams.set("application_name", schema);
  return {
    url: url.href,
    close: async () => {
      await admin.query(`DROP SCHEMA ${schema} CASCADE`);
      await admin.end();
      await stopServer();
    },
  };
}

/** Resolves once `count` of this test's connections wait for a lock: they are queued, in the order they came. */
export async function waitForLockWaiters(pool: pg.Pool, count: number): Promise<void> {
  const deadline = Date.now() + 10_000;
  while (Date.now() < deadline) {
    const waiting = await pool.query(
      `SELECT 1 FROM pg_stat_activity
        WHERE application_name = current_setting('application_name') AND wait_event_type = 'Lock'`,
    );
    if (waiting.rowCount === count) return;
    await delay(10);
  }
  throw new Error(`Expected ${count} connections to wait for a lock.`);
}
