import "../testing/quiet.js";
import assert from "node:assert/strict";
import { EventEmitter } from "node:events";
import { afterEach, beforeEach, describe, it } from "node:test";
import { setImmediate as macrotask, setTimeout as delay } from "node:timers/promises";
import type { ChannelModel } from "amqplib";
import { config } from "../config.js";
import type { OutboxRow } from "../contracts/massTransit.js";
import { logger } from "../observability.js";
import { FAILED_SAGA_QUEUE, MessageBus } from "./bus.js";

describe("the saga queues", () => {
  // Both exist in RabbitMQ and hold messages across an upgrade: under another name the new version would never
  // read what waits in the old queue.
  it("keep their names", () => {
    assert.equal(config.sagaQueue, "order-service-saga");
    assert.equal(FAILED_SAGA_QUEUE, "order-service-saga_failed");
  });
});

/** One granted connection with its channel; both can be cut like the broker does it. */
class FakeConnection extends EventEmitter {
  readonly log: string[] = [];
  isClosed = false;
  readonly channel = Object.assign(new EventEmitter(), {
    prefetch: async (count: number) => this.log.push(`prefetch ${count}`),
    assertQueue: async (queue: string) => this.log.push(`queue ${queue}`),
    assertExchange: async (exchange: string) => this.log.push(`exchange ${exchange.split(":")[1]}`),
    bindQueue: async (queue: string, exchange: string) => this.log.push(`bind ${queue} to ${exchange.split(":")[1]}`),
    consume: async (queue: string) => {
      this.log.push(`consume ${queue}`);
      return { consumerTag: "tag" };
    },
    cancel: async () => this.log.push("cancel"),
    publish: (exchange: string, _key: string, _body: Buffer, _options: object, confirm: (err: unknown) => void) => {
      this.log.push(`publish to ${exchange.split(":")[1]}`);
      confirm(null);
    },
    close: async () => {
      this.log.push("close channel");
      this.channel.emit("close");
    },
  });

  async createConfirmChannel() {
    return this.channel;
  }

  async close() {
    if (this.isClosed) throw new Error("Connection closed");
    this.cut();
  }

  /** The end of a connection, however it comes: its channel ends with it. */
  cut(reason?: Error) {
    if (this.isClosed) return;
    this.isClosed = true;
    this.log.push("closed");
    this.channel.emit("close");
    this.emit("close", reason);
  }
}

describe("MessageBus", () => {
  let connections: FakeConnection[];
  let attempts: number;
  /** What the next attempts to connect run into, before the broker answers again. */
  let failures: Error[];
  let stopping: AbortController;
  let bus: MessageBus;

  beforeEach(() => {
    connections = [];
    attempts = 0;
    failures = [];
    stopping = new AbortController();
    bus = new MessageBus(async () => {}, stopping.signal, connect, 0);
  });
  afterEach(() => stopping.abort());

  const connect = async () => {
    attempts++;
    const failure = failures.shift();
    if (failure) throw failure;
    const connection = new FakeConnection();
    connections.push(connection);
    return connection as unknown as ChannelModel;
  };
  const until = async (isTrue: () => boolean) => {
    const deadline = Date.now() + 5_000;
    while (!isTrue()) {
      assert(Date.now() < deadline, `never true: ${isTrue}`);
      await macrotask();
    }
  };
  const withCode = (code: string) => Object.assign(new Error(code), { code });
  const row: OutboxRow = {
    id: "1", message_type: "OrderCompletedEvent", payload: {}, route: "exchange", route_target: "Element.Shared.Events:OrderCompletedEvent",
  };

  it("declares both queues, binds every event the saga reads, and only then consumes", async () => {
    bus.start();
    await until(() => bus.isOpen);
    const [{ log }] = connections;
    assert.deepEqual(log.slice(0, 3), ["prefetch 16", `queue ${config.sagaQueue}`, `queue ${FAILED_SAGA_QUEUE}`]);
    const events = [
      "PaymentFailedEvent", "PaymentProcessedEvent", "ShipmentDispatchedEvent", "ShipmentFailedEvent",
      "StockReservationFailedEvent", "StockReservedEvent", "UserDeletedEvent",
    ];
    assert.deepEqual(log.filter((line) => line.startsWith("bind")).sort(), events.map((event) => `bind ${config.sagaQueue} to ${event}`));
    assert.equal(log.at(-1), `consume ${config.sagaQueue}`);
  });

  it("connects again when the broker goes away, and consumes and publishes on the new channel", async () => {
    bus.start();
    await until(() => bus.isOpen);
    assert.deepEqual(await bus.publish([row]), ["1"]);
    failures = [withCode("ECONNREFUSED"), withCode("ENOTFOUND")];
    connections[0].cut(new Error("CONNECTION_FORCED"));
    assert.equal(bus.isOpen, false);
    assert.throws(() => bus.assertOpen(), /RabbitMQ/);
    await assert.rejects(async () => bus.publish([row]), /RabbitMQ/);

    await until(() => bus.isOpen);
    assert.equal(attempts, 4);
    bus.assertOpen();
    const { log } = connections[1];
    assert.equal(log.at(-1), `consume ${config.sagaQueue}`);
    await bus.publish([row]);
    assert.deepEqual(log.slice(-2), ["exchange OrderCompletedEvent", "publish to OrderCompletedEvent"], "a new broker may not know the exchange");
  });

  it("starts over when only the channel dies, because nothing is consumed on a closed one", async () => {
    bus.start();
    await until(() => bus.isOpen);
    connections[0].channel.emit("error", new Error("PRECONDITION_FAILED - delivery acknowledgement timed out"));
    connections[0].channel.emit("close");
    await until(() => connections.length === 2 && bus.isOpen);
    assert.equal(connections[0].isClosed, true);
  });

  it("does not wait for a goodbye from a broker that is gone", async () => {
    bus.start();
    await until(() => bus.isOpen);
    const [connection] = connections;
    // The heartbeat ends the connection in the end; the driver then never answers the close.
    connection.close = () => {
      setImmediate(() => connection.cut(new Error("Heartbeat timeout")));
      return new Promise(() => {});
    };
    connection.channel.emit("close");
    await until(() => connections.length === 2 && bus.isOpen);
  });

  it("closes a connection it could not set up and tries again", async () => {
    const setUpFails = async () => {
      const connection = await connect();
      if (attempts === 1) connections[0].channel.assertQueue = () => Promise.reject(new Error("broker is still starting"));
      return connection;
    };
    bus = new MessageBus(async () => {}, stopping.signal, setUpFails, 0);
    bus.start();
    await until(() => bus.isOpen);
    assert.deepEqual([connections.length, connections[0].isClosed], [2, true]);
  });

  it("says once in every outage why the broker cannot be reached, however often it tries", async (t) => {
    const lines: string[] = [];
    for (const level of ["error", "warn", "info"] as const) {
      t.mock.method(logger, level, (details: { err?: Error }, text?: string) => {
        lines.push(text ? `${level}: ${text}${details.err ? ` (${details.err.message})` : ""}` : `${level}: ${details}`);
      });
    }
    failures = Array.from({ length: 60 }, (_, index) => withCode(index % 2 ? "ENOTFOUND" : "EAI_AGAIN"));
    bus.start();
    await until(() => bus.isOpen);
    assert.equal(attempts, 61);
    assert.deepEqual(lines, [
      "error: RabbitMQ cannot be reached; trying on (EAI_AGAIN)",
      "error: RabbitMQ cannot be reached; trying on (ENOTFOUND)",
      "info: RabbitMQ connected",
    ]);

    lines.length = 0;
    failures = [withCode("EAI_AGAIN"), withCode("EAI_AGAIN")];
    connections[0].cut(new Error("gone"));
    await until(() => connections.length === 2 && bus.isOpen);
    assert.deepEqual(lines, [
      "error: RabbitMQ connection lost; connecting again (gone)",
      "error: RabbitMQ cannot be reached; trying on (EAI_AGAIN)",
      "info: RabbitMQ connected",
    ]);
  });

  it("closes the channel before the connection when the service stops, and does not come back", async () => {
    bus.start();
    await until(() => bus.isOpen);
    stopping.abort();
    await bus.stopConsuming();
    await bus.close();
    await delay(20);
    assert.deepEqual(connections[0].log.slice(-3), ["cancel", "close channel", "closed"]);
    assert.equal(attempts, 1);
  });

  it("stops at once while the broker is away", async () => {
    failures = Array.from({ length: 1000 }, () => withCode("ECONNREFUSED"));
    bus = new MessageBus(async () => {}, stopping.signal, connect, 60_000);
    bus.start();
    await macrotask();
    stopping.abort();
    await bus.stopConsuming();
    await bus.close();
    assert.equal(attempts, 1);
  });
});
