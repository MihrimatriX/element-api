import type { ConfirmChannel, Options } from "amqplib";
import {
  exchangeName,
  MASSTRANSIT_CONTENT_TYPE,
  wrapEnvelope,
  wrapHeaders,
  type OutboxRow,
} from "../contracts/massTransit.js";
import { logger } from "../observability.js";

/** Default exchange: routes a message straight to the queue its routing key names. */
const DIRECT_TO_QUEUE = "";

/**
 * Publishes one message and resolves once RabbitMQ has taken it over; rejects when it refuses. Each message
 * has its own confirm: the channel-wide waitForConfirms() only sees messages still open when it is called,
 * so a refusal that came a moment earlier would pass for a success and the event would be lost.
 */
export function publishConfirmed(
  channel: ConfirmChannel,
  exchange: string,
  routingKey: string,
  body: Buffer,
  options: Options.Publish,
): Promise<void> {
  return new Promise((resolve, reject) => {
    channel.publish(exchange, routingKey, body, options, (err) => (err ? reject(err) : resolve()));
  });
}

/** Sends outbox rows to RabbitMQ as MassTransit envelopes, on one channel. */
export class OutboxPublisher {
  // Once for each channel: behind the next one there may be a broker that has lost its exchanges.
  readonly #assertedExchanges = new Set<string>();

  constructor(private readonly channel: ConfirmChannel) {}

  /**
   * Publishes the rows in the given order and waits for the broker's answer to each.
   * Returns the ids it accepted; the others are logged and left for the next attempt.
   */
  async publish(rows: readonly OutboxRow[]): Promise<string[]> {
    // Exchanges first: waiting for one between two sends would let a later row overtake.
    for (const row of rows) {
      if (row.route === "exchange") await this.#assertExchange(targetOf(row));
    }
    const answers = await Promise.allSettled(rows.map((row) => this.#send(row)));
    const refusals = answers.filter((answer) => answer.status === "rejected");
    const idsOf = (status: "fulfilled" | "rejected") =>
      rows.filter((_, index) => answers[index].status === status).map((row) => row.id);
    if (refusals.length > 0) {
      // One line for the batch: a channel that closes refuses all of it.
      const messageIds = idsOf("rejected");
      logger.error({ err: refusals[0].reason, messageIds }, "RabbitMQ did not take every outbox message");
    }
    return idsOf("fulfilled");
  }

  #send(row: OutboxRow): Promise<void> {
    const [exchange, routingKey] =
      row.route === "queue" ? [DIRECT_TO_QUEUE, row.route_target] : [targetOf(row), ""];
    return publishConfirmed(
      this.channel,
      exchange,
      routingKey,
      wrapEnvelope(row.message_type, row.payload, row.id),
      {
        headers: wrapHeaders(row.message_type),
        contentType: MASSTRANSIT_CONTENT_TYPE,
        persistent: true,
      },
    );
  }

  async #assertExchange(exchange: string): Promise<void> {
    if (this.#assertedExchanges.has(exchange)) return;
    await this.channel.assertExchange(exchange, "fanout", { durable: true });
    this.#assertedExchanges.add(exchange);
  }
}

function targetOf(row: OutboxRow): string {
  return row.route_target || exchangeName(row.message_type);
}
