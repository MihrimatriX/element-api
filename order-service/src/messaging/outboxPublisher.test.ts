import "../testing/quiet.js";
import assert from "node:assert/strict";
import { describe, it } from "node:test";
import type { ConfirmChannel, Options } from "amqplib";
import type { OutboxRow } from "../contracts/massTransit.js";
import { logger } from "../observability.js";
import { OutboxPublisher } from "./outboxPublisher.js";

const row = (id: string, overrides: Partial<OutboxRow> = {}): OutboxRow => ({
  id,
  message_type: "OrderCompletedEvent",
  payload: { orderId: id },
  route: "exchange",
  route_target: "Element.Shared.Events:OrderCompletedEvent",
  ...overrides,
});

/** A broker that answers each message at once, and refuses the ones named in `refused`. */
function fakeChannel(refused: string[] = []) {
  const log: string[] = [];
  const channel = {
    assertExchange: async (exchange: string) => {
      log.push(`assert ${exchange}`);
    },
    publish: (
      exchange: string,
      routingKey: string,
      body: Buffer,
      _options: Options.Publish,
      confirm: (err: unknown) => void,
    ) => {
      const { messageId } = JSON.parse(body.toString());
      log.push(`publish ${messageId} to ${exchange || "queue"}:${routingKey}`);
      confirm(refused.includes(messageId) ? new Error("message nacked") : null);
      return true;
    },
  };
  return { log, channel: channel as unknown as ConfirmChannel };
}

describe("OutboxPublisher", () => {
  it("sends the rows in order, each under its own id, and creates each exchange once beforehand", async () => {
    const { log, channel } = fakeChannel();
    const publisher = new OutboxPublisher(channel);
    const status = "Element.Shared.Events:UpdateOrderStatusEvent";
    const rows = [row("1"), row("2", { message_type: "UpdateOrderStatusEvent", route_target: status }), row("3")];
    assert.deepEqual(await publisher.publish(rows), ["1", "2", "3"]);
    assert.deepEqual(await publisher.publish([row("4")]), ["4"]);
    const completed = "Element.Shared.Events:OrderCompletedEvent";
    assert.deepEqual(log, [
      `assert ${completed}`,
      `assert ${status}`,
      `publish 1 to ${completed}:`,
      `publish 2 to ${status}:`,
      `publish 3 to ${completed}:`,
      `publish 4 to ${completed}:`,
    ]);
  });

  it("does not take a refusal for a success, however early it comes", async () => {
    // The channel-wide waitForConfirms() misses an answer that came before it was called.
    const { channel } = fakeChannel(["1", "3"]);
    assert.deepEqual(await new OutboxPublisher(channel).publish([row("1"), row("2"), row("3")]), ["2"]);
  });

  it("reports a batch the broker did not take in one line, not one for each message", async (t) => {
    const lines: object[] = [];
    t.mock.method(logger, "error", (details: object) => lines.push(details));
    const { channel } = fakeChannel(["1", "3"]);
    await new OutboxPublisher(channel).publish([row("1"), row("2"), row("3")]);
    assert.equal(lines.length, 1);
    assert.deepEqual((lines[0] as { messageIds: string[] }).messageIds, ["1", "3"]);
  });

  it("sends a row addressed to a queue straight there", async () => {
    const { log, channel } = fakeChannel();
    await new OutboxPublisher(channel).publish([row("1", { route: "queue", route_target: "wallet-service" })]);
    assert.deepEqual(log, ["publish 1 to queue:wallet-service"]);
  });
});
