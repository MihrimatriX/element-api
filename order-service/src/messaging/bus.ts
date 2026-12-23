import { setTimeout as delay } from "node:timers/promises";
import amqp from "amqplib";
import { config } from "../config.js";
import { exchangeName, type ConsumedEventType, type OutboxRow } from "../contracts/massTransit.js";
import { logger } from "../observability.js";
import { OutboxPublisher } from "./outboxPublisher.js";
import { SagaConsumer, type MessageHandler } from "./sagaConsumer.js";

type AmqpConnection = Awaited<ReturnType<typeof amqp.connect>>;

/** Most unacknowledged saga messages RabbitMQ hands this process at once. */
const SAGA_PREFETCH_COUNT = 16;

/** Longest wait for the broker to take a connection; the name of a stopped container alone can take 10 s to look up. */
const CONNECT_TIMEOUT_MS = 5_000;
/**
 * A broker that falls silent is taken for lost after two of these. RabbitMQ's own 60 s would be longer than an
 * order may wait for an answer.
 */
const HEARTBEAT_SECONDS = 10;
/** Pause before the next attempt to connect. */
const RECONNECT_DELAY_MS = 2_000;

/** Parking queue for saga messages that still failed after every retry. */
export const FAILED_SAGA_QUEUE = `${config.sagaQueue}_failed`;

/**
 * The events whose fanout exchange is bound to the saga queue. A record instead of a list, so that the
 * compiler reports a forgotten one: without its binding the event would never arrive.
 */
const CONSUMED_EVENTS: Readonly<Record<ConsumedEventType, true>> = {
  StockReservedEvent: true,
  StockReservationFailedEvent: true,
  PaymentProcessedEvent: true,
  PaymentFailedEvent: true,
  ShipmentDispatchedEvent: true,
  ShipmentFailedEvent: true,
  UserDeletedEvent: true,
};

/** An open channel and what lives on it. None of it survives the channel. */
interface Line {
  readonly channel: amqp.ConfirmChannel;
  readonly consumer: SagaConsumer;
  readonly publisher: OutboxPublisher;
}

/**
 * The service's place on RabbitMQ: consumes the saga queue and publishes the outbox. A lost connection is opened
 * again in the process, for as long as it takes: messages wait in the queue meanwhile, events in the outbox, and
 * everything that needs only the database goes on.
 */
export class MessageBus {
  #line: Line | null = null;

  constructor(
    private readonly handle: MessageHandler,
    private readonly stopping: AbortSignal,
    private readonly connect: () => Promise<AmqpConnection> = connectToBroker,
    private readonly reconnectDelayMs = RECONNECT_DELAY_MS,
  ) {}

  get isOpen(): boolean {
    return this.#line !== null;
  }

  /** Throws while RabbitMQ is away (used by the health check). */
  assertOpen(): void {
    this.#openLine();
  }

  /** Publishes outbox rows; returns the ids the broker accepted. */
  async publish(rows: readonly OutboxRow[]): Promise<string[]> {
    return this.#openLine().publisher.publish(rows);
  }

  /** Connects, and again after every loss, until the service stops. */
  start(): void {
    void this.#stayConnected();
  }

  /** Takes no new messages and waits for the ones being handled. */
  async stopConsuming(): Promise<void> {
    await this.#line?.consumer.stop();
  }

  /**
   * Closes the channel, and the connection after it. In this order, because only the closed channel proves that
   * the broker has read everything sent on it: closing the connection right away can overtake the last
   * acknowledgement, and the message it was for would be delivered again.
   */
  async close(): Promise<void> {
    await this.#line?.channel.close();
  }

  #openLine(): Line {
    if (!this.#line) throw new Error("RabbitMQ is not connected");
    return this.#line;
  }

  async #stayConnected(): Promise<void> {
    // One line for each cause, not for each attempt: an outage can last for hours.
    const reported = new Set<string>();
    while (!this.stopping.aborted) {
      try {
        const reason = await this.#serve();
        reported.clear();
        if (!this.stopping.aborted) logger.error({ err: reason }, "RabbitMQ connection lost; connecting again");
      } catch (err) {
        const cause = String((err as { code?: unknown }).code ?? err);
        if (!reported.has(cause)) logger.error({ err }, "RabbitMQ cannot be reached; trying on");
        reported.add(cause);
      }
      await delay(this.reconnectDelayMs, undefined, { signal: this.stopping }).catch(() => {});
    }
  }

  /** Works on one connection until it is lost and resolves with the reason. Throws when it cannot be set up. */
  async #serve(): Promise<Error | undefined> {
    const connection = await this.connect();
    let reason: Error | undefined;
    // An "error" event nobody listens to ends the process; "close" always follows it.
    const remember = (err?: Error) => (reason ??= err);
    connection.on("error", remember);
    const isClosed = new Promise<void>((resolve) =>
      connection.once("close", (err?: Error) => {
        remember(err);
        resolve();
      }),
    );
    try {
      const channel = await connection.createConfirmChannel();
      channel.on("error", remember);
      const isLost = new Promise<void>((resolve) =>
        channel.once("close", () => {
          this.#line = null;
          resolve();
        }),
      );
      await declareQueues(channel);
      const consumer = new SagaConsumer(channel, config.sagaQueue, FAILED_SAGA_QUEUE, this.handle, this.stopping);
      await consumer.start();
      this.#line = { channel, consumer, publisher: new OutboxPublisher(channel) };
      logger.info("RabbitMQ connected");
      await isLost;
    } finally {
      this.#line = null;
      // The channel may have gone alone, and nothing is ever consumed on this connection again. The event is
      // what to wait for: close() gets no answer from a broker that is gone.
      connection.close().catch(() => {});
      await isClosed;
    }
    return reason;
  }
}

function connectToBroker(): Promise<AmqpConnection> {
  const user = encodeURIComponent(config.rabbitUser);
  const password = encodeURIComponent(config.rabbitPass);
  const url = `amqp://${user}:${password}@${config.rabbitHost}:${config.rabbitPort}?heartbeat=${HEARTBEAT_SECONDS}`;
  return amqp.connect(url, { timeout: CONNECT_TIMEOUT_MS });
}

/** Declares the saga queue and its failed queue, and binds the saga queue to the exchange of every consumed event. */
async function declareQueues(channel: amqp.ConfirmChannel): Promise<void> {
  await channel.prefetch(SAGA_PREFETCH_COUNT);
  await channel.assertQueue(config.sagaQueue, { durable: true });
  await channel.assertQueue(FAILED_SAGA_QUEUE, { durable: true });
  for (const type of Object.keys(CONSUMED_EVENTS) as ConsumedEventType[]) {
    const exchange = exchangeName(type);
    await channel.assertExchange(exchange, "fanout", { durable: true });
    await channel.bindQueue(config.sagaQueue, exchange, "");
  }
}
