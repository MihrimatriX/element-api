import { setTimeout as delay } from "node:timers/promises";
import type { ConfirmChannel, ConsumeMessage } from "amqplib";
import { logger } from "../observability.js";
import { publishConfirmed } from "./outboxPublisher.js";

/** A failing saga message is re-queued this many times before it is parked in the failed queue. */
const MAX_RETRIES = 4;
/** Pause before re-queueing, so that whatever was in the way can pass. */
const RETRY_DELAY_MS = 1000;
const RETRY_COUNT_HEADER = "x-retry-count";

/** A message no retry can help: not JSON, or without the id it is about. */
export class UnusableMessageError extends Error {}

/** Handles one message body; throwing means it was not handled. */
export type MessageHandler = (body: Buffer) => Promise<void>;

/** Reads one queue and settles every message: handled, tried again, or parked where somebody can look at it. */
export class SagaConsumer {
  readonly #inFlight = new Set<Promise<void>>();
  #consumerTag = "";

  constructor(
    private readonly channel: ConfirmChannel,
    private readonly queue: string,
    private readonly failedQueue: string,
    private readonly handle: MessageHandler,
    private readonly stopping: AbortSignal,
    private readonly retryDelayMs = RETRY_DELAY_MS,
  ) {}

  async start(): Promise<void> {
    const { consumerTag } = await this.channel.consume(this.queue, (message) => {
      // RabbitMQ delivers null when the consumer is cancelled.
      if (!message) return;
      const settling = this.settle(message)
        .catch((err) => logger.error({ err }, "Saga message could not be settled; RabbitMQ will redeliver it"))
        .finally(() => this.#inFlight.delete(settling));
      this.#inFlight.add(settling);
    });
    this.#consumerTag = consumerTag;
  }

  /** Takes no new messages and waits for the ones being handled, so the channel can be closed after it. */
  async stop(): Promise<void> {
    await this.channel.cancel(this.#consumerTag);
    await Promise.all(this.#inFlight);
  }

  async settle(message: ConsumeMessage): Promise<void> {
    try {
      await this.handle(message.content);
    } catch (err) {
      // On the way out nothing is counted or parked: the next start gets the message as it was.
      if (this.stopping.aborted) return this.channel.nack(message, false, true);
      return this.#retryOrPark(message, err);
    }
    this.channel.ack(message);
  }

  /**
   * Re-publishes the message with an incremented retry counter (to the failed queue once the retries are
   * used up, or at once when no retry can help) and acks the original only after the broker confirmed the
   * copy, so no event is lost. If even that fails, the original goes back onto the queue.
   */
  async #retryOrPark(message: ConsumeMessage, err: unknown): Promise<void> {
    const attempts = Number(message.properties.headers?.[RETRY_COUNT_HEADER] || 0);
    const isFinal = err instanceof UnusableMessageError || attempts >= MAX_RETRIES;
    logger.error({ err, attempts, parked: isFinal }, "Saga handler error");
    try {
      if (!isFinal) await delay(this.retryDelayMs);
      await publishConfirmed(this.channel, "", isFinal ? this.failedQueue : this.queue, message.content, {
        ...message.properties,
        persistent: true,
        headers: { ...message.properties.headers, [RETRY_COUNT_HEADER]: attempts + 1 },
      });
      this.channel.ack(message);
    } catch {
      this.channel.nack(message, false, true);
    }
  }
}
