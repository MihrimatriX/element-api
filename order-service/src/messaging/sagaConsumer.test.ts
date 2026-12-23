import "../testing/quiet.js";
import assert from "node:assert/strict";
import { describe, it } from "node:test";
import type { ConfirmChannel, ConsumeMessage, Options } from "amqplib";
import { SagaConsumer, UnusableMessageError, type MessageHandler } from "./sagaConsumer.js";

const QUEUE = "saga";
const FAILED_QUEUE = "saga_failed";

const message = (headers: Record<string, unknown> = {}) =>
  ({
    content: Buffer.from("body"),
    properties: { contentType: "application/vnd.masstransit+json", headers },
  }) as unknown as ConsumeMessage;

/** Records what happens to messages; the broker takes a copy unless `refusesCopies`. */
function fakeBroker(refusesCopies = false) {
  const log: string[] = [];
  let deliver: (message: ConsumeMessage | null) => void = () => {};
  const channel = {
    consume: async (_queue: string, onMessage: typeof deliver) => {
      deliver = onMessage;
      return { consumerTag: "tag" };
    },
    cancel: async (tag: string) => {
      log.push(`cancel ${tag}`);
    },
    publish: (_exchange: string, queue: string, body: Buffer, options: Options.Publish, confirm: (err: unknown) => void) => {
      log.push(`${body} to ${queue} as attempt ${options.headers?.["x-retry-count"]}`);
      confirm(refusesCopies ? new Error("message nacked") : null);
      return true;
    },
    ack: () => log.push("ack"),
    nack: (_message: ConsumeMessage, _all: boolean, requeue: boolean) => log.push(`nack requeue=${requeue}`),
  };
  return { log, channel: channel as unknown as ConfirmChannel, deliver: (delivered: ConsumeMessage | null) => deliver(delivered) };
}

const running = new AbortController().signal;

async function settle(handler: MessageHandler, delivered: ConsumeMessage, broker = fakeBroker(), stopping = running) {
  await new SagaConsumer(broker.channel, QUEUE, FAILED_QUEUE, handler, stopping, 0).settle(delivered);
  return broker.log;
}
const failing: MessageHandler = async () => {
  throw new Error("database down");
};

describe("SagaConsumer", () => {
  it("acknowledges a handled message", async () => {
    assert.deepEqual(await settle(async () => {}, message()), ["ack"]);
  });

  it("queues a failed message again, and acknowledges the original only after the copy is safe", async () => {
    assert.deepEqual(await settle(failing, message()), [`body to ${QUEUE} as attempt 1`, "ack"]);
    assert.deepEqual(await settle(failing, message({ "x-retry-count": 3 })), [`body to ${QUEUE} as attempt 4`, "ack"]);
  });

  it("parks a message that failed the first time and four more", async () => {
    assert.deepEqual(await settle(failing, message({ "x-retry-count": 4 })), [`body to ${FAILED_QUEUE} as attempt 5`, "ack"]);
  });

  it("parks at once what no retry can help", async () => {
    const unusable: MessageHandler = async () => {
      throw new UnusableMessageError("not JSON");
    };
    assert.deepEqual(await settle(unusable, message()), [`body to ${FAILED_QUEUE} as attempt 1`, "ack"]);
  });

  it("gives the original back when the broker does not take the copy", async () => {
    assert.deepEqual(await settle(failing, message(), fakeBroker(true)), [
      `body to ${QUEUE} as attempt 1`,
      "nack requeue=true",
    ]);
  });

  it("gives a message that fails while the service stops back as it was, neither counted nor parked", async () => {
    const stopping = AbortSignal.abort();
    for (const attempts of [0, 4]) {
      const delivered = message({ "x-retry-count": attempts });
      assert.deepEqual(await settle(failing, delivered, fakeBroker(), stopping), ["nack requeue=true"]);
    }
    assert.deepEqual(await settle(async () => {}, message(), fakeBroker(), stopping), ["ack"]);
  });

  it("stops by taking no more messages and finishing the one it has", async () => {
    const broker = fakeBroker();
    let finish!: () => void;
    const work = new Promise<void>((resolve) => (finish = resolve));
    const consumer = new SagaConsumer(broker.channel, QUEUE, FAILED_QUEUE, () => work, running);
    await consumer.start();
    broker.deliver(message());
    broker.deliver(null);
    const stopped = consumer.stop().then(() => broker.log.push("stopped"));
    setImmediate(finish);
    await stopped;
    assert.deepEqual(broker.log, ["cancel tag", "ack", "stopped"]);
  });
});
