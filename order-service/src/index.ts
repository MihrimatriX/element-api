import { createApp } from "./app.js";
import { OrderQueries } from "./application/orderQueries.js";
import { OrderSaga } from "./application/orderSaga.js";
import { PlaceOrder } from "./application/placeOrder.js";
import { config } from "./config.js";
import { DatabaseOutages } from "./databaseOutage.js";
import { PgOrderReader } from "./db/orderReader.js";
import { PgOrderStore } from "./db/orderStore.js";
import { drainOutbox } from "./db/outboxDispatcher.js";
import { createPool, SCHEMA_ANSWER_TIMEOUT_MS } from "./db/pool.js";
import { initDb } from "./db/schema.js";
import { runHealthChecks } from "./health.js";
import { MessageBus } from "./messaging/bus.js";
import { logger } from "./observability.js";
import { startPolling, type Poller } from "./polling.js";
import { eraseDeletedAccounts } from "./saga/accountEraser.js";
import { createSagaMessageHandler } from "./saga/messageTranslator.js";
import { TimeoutSweeper } from "./saga/timeoutSweeper.js";
import { HttpMarket, HttpWallets } from "./services/siblingServices.js";

/** docker stop grace: force-exit if draining takes longer than this. */
const SHUTDOWN_TIMEOUT_MS = 8000;

/** Aborted by the first stop signal: nothing waits for a database or a broker any longer. */
const stopping = new AbortController();

/**
 * Composition root: the one place that knows which adapter stands behind which port. The HTTP API comes first
 * and stays: while PostgreSQL or RabbitMQ is away, at start-up or later, it answers what it can and 503 for the
 * rest. Everything in the background waits until the tables are ready.
 */
async function main(): Promise<void> {
  const pool = createPool(config.databaseUrl);
  const outages = new DatabaseOutages(() => pool.query("SELECT 1"), stopping.signal);
  const orders = new PgOrderStore(pool, config.sagaTimeoutSeconds);
  const orderSaga = new OrderSaga(orders, config.creditLimit);
  const market = new HttpMarket({
    catalog: config.catalogServiceUrl,
    inventory: config.inventoryServiceUrl,
    compound: config.compoundServiceUrl,
  });
  const wallets = new HttpWallets(config.walletServiceUrl, config.internalApiKey);

  // A message in hand waits for the database as long as it takes: unacknowledged, not counted as a failed attempt.
  const handleMessage = createSagaMessageHandler(orderSaga);
  const bus = new MessageBus((body) => outages.outlast(() => handleMessage(body)), stopping.signal);
  const sweeper = new TimeoutSweeper(orderSaga, config.sagaSweepMs);
  const workers: Poller[] = [];

  let areTablesReady = false;
  const checkDatabase = async () => {
    if (!areTablesReady) throw new Error("The tables are not ready");
    await pool.query("SELECT 1");
  };
  const app = createApp({
    placeOrder: new PlaceOrder(orders, market, wallets, config.creditLimit),
    orderSaga,
    orderQueries: new OrderQueries(new PgOrderReader(pool)),
    internalApiKey: config.internalApiKey,
    checkHealth: () => runHealthChecks({ PostgreSQL: checkDatabase, RabbitMQ: () => bus.assertOpen() }),
  });
  const server = app.listen(config.port, () => {
    logger.info({ port: config.port }, "order-service listening");
  });

  // docker stop: drain, then exit. Unacked saga messages are redelivered and deduped
  // via processed_messages, so anything cut off here is safe to replay.
  const shutdown = async (signal: NodeJS.Signals) => {
    logger.info({ signal }, "order-service shutting down");
    setTimeout(() => process.exit(1), SHUTDOWN_TIMEOUT_MS);
    stopping.abort();
    try {
      await Promise.all([bus.stopConsuming(), ...workers.map((worker) => worker.stop())]);
      await new Promise((resolve) => server.close(resolve));
      await bus.close();
      await pool.end();
      process.exit(0);
    } catch (err) {
      logger.error({ err }, "Shutdown failed");
      process.exit(1);
    }
  };
  process.once("SIGTERM", shutdown);
  process.once("SIGINT", shutdown);

  const schemaPool = createPool(config.databaseUrl, { answerTimeoutMs: SCHEMA_ANSWER_TIMEOUT_MS });
  await outages.outlast(() => initDb(schemaPool));
  await schemaPool.end();
  areTablesReady = true;
  bus.start();

  const inBackground = (name: string, everyMs: number, job: () => Promise<void>) =>
    workers.push(startPolling(name, everyMs, () => outages.outlast(job)));
  // Without a broker nobody takes the events, and no answer can reach an order that waits for one.
  const whileConnected = (job: () => Promise<void>) => async () => {
    if (bus.isOpen) await job();
  };
  inBackground("Outbox dispatch", config.outboxPollMs, whileConnected(() => drainOutbox(pool, (rows) => bus.publish(rows))));
  inBackground("Saga timeout sweep", config.sagaSweepMs, whileConnected(() => sweeper.run()));
  inBackground("Erasing deleted accounts", config.sagaSweepMs, () => eraseDeletedAccounts(orderSaga));
}

main().catch((err) => {
  // A stop signal also ends the wait for the database; shutdown() is on its way then.
  if (stopping.signal.aborted) return;
  logger.fatal({ err }, "order-service failed to start");
  process.exit(1);
});
