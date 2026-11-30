import assert from "node:assert/strict";
import { describe, it } from "node:test";
import {
  REOPEN_AFTER_MS,
  SILENT_AFTER_MS,
  applyElementPrices,
  applyQuotes,
  createPriceStream,
  parseFrame,
} from "../src/services/priceStream.ts";

const gold = { symbol: "AU", last: 75, change24hPct: 1.5, bid: 74.4, ask: 75.6 };
const frameOf = (...prices) => JSON.stringify({ changedAt: "2026-11-30T10:00:15Z", prices });

/** A browser stand-in: fake EventSource objects, a tab that can be hidden, and timers run by hand. */
function browser({ hasEventSource = true } = {}) {
  const sources = [];
  const timers = new Map();
  let nextTimer = 1;
  let now = 0;
  let hidden = false;
  let tabListener = null;

  const deps = {
    open: hasEventSource
      ? () => {
          const listeners = new Map();
          const source = {
            readyState: 0,
            closed: false,
            addEventListener: (type, listener) => listeners.set(type, listener),
            close() {
              this.closed = true;
              this.readyState = 2;
            },
            /** What the server (or the network) does to this connection. */
            emit: (type, data) => listeners.get(type)?.({ data }),
          };
          sources.push(source);
          return source;
        }
      : null,
    isHidden: () => hidden,
    onVisibilityChange: (listener) => {
      tabListener = listener;
      return () => {
        tabListener = null;
      };
    },
    setTimer: (callback, ms) => {
      const id = nextTimer++;
      timers.set(id, { at: now + ms, callback });
      return id;
    },
    clearTimer: (id) => timers.delete(id),
  };

  return {
    deps,
    sources,
    get current() {
      return sources.at(-1);
    },
    get watchesTab() {
      return tabListener !== null;
    },
    setHidden(value) {
      hidden = value;
      tabListener?.();
    },
    /** Lets `ms` pass and runs the timers that came due, in order. */
    wait(ms) {
      now += ms;
      for (const [id, timer] of [...timers].sort((a, b) => a[1].at - b[1].at)) {
        if (timer.at > now || !timers.has(id)) continue;
        timers.delete(id);
        timer.callback();
      }
    },
  };
}

describe("applying a price frame", () => {
  it("replaces the quote fields of the named rows and keeps everything else", () => {
    const board = [
      { symbol: "Au", last: 74, bid: 73, ask: 75, change24hPct: 0.2, availableStock: 1000 },
      { symbol: "Fe", last: 0.4, bid: 0.39, ask: 0.41, change24hPct: null, availableStock: 5 },
    ];

    const next = applyQuotes(board, [gold]);

    assert.deepEqual(next[0], { symbol: "Au", last: 75, bid: 74.4, ask: 75.6, change24hPct: 1.5, availableStock: 1000 });
    assert.equal(next[1], board[1], "a row the frame does not name is the same object");
    assert.equal(board[0].last, 74, "the list it was given is not changed");
  });

  it("returns the same list when the frame names none of its rows, so nothing re-renders", () => {
    const board = [{ symbol: "Fe", last: 0.4, bid: 0.39, ask: 0.41, change24hPct: null }];

    assert.equal(applyQuotes(board, [gold]), board);
    assert.equal(applyQuotes(board, []), board);
  });

  it("gives the named elements the new last price and leaves the others alone", () => {
    const elements = [
      { symbol: "Au", name: "Altın", currentPrice: 74, pricePerGram: 74, availableStock: 9 },
      { symbol: "Fe", name: "Demir", currentPrice: 0.4, pricePerGram: 0.4 },
    ];

    const next = applyElementPrices(elements, [gold]);

    assert.deepEqual(next[0], { symbol: "Au", name: "Altın", currentPrice: 75, pricePerGram: 75, availableStock: 9 });
    assert.equal(next[1], elements[1]);
    assert.equal(applyElementPrices(elements, [{ ...gold, symbol: "Xx" }]), elements);
  });
});

describe("reading a prices event", () => {
  it("keeps usable quotes and treats a missing 24h change as unknown", () => {
    const frame = parseFrame(
      frameOf(gold, { symbol: "Fe", last: 0.4, bid: 0.39, ask: 0.41, change24hPct: null }),
    );

    assert.equal(frame.changedAt, "2026-11-30T10:00:15Z");
    assert.deepEqual(frame.prices[0], gold);
    assert.equal(frame.prices[1].change24hPct, null);
  });

  it("drops a quote that could put a broken price on the page", () => {
    const frame = parseFrame(
      frameOf(gold, { symbol: "Fe", last: "0.4", bid: 0.39, ask: 0.41 }, { last: 1, bid: 1, ask: 1 }, null),
    );

    assert.deepEqual(frame.prices, [gold]);
  });

  it("is null for anything that is not a frame", () => {
    assert.equal(parseFrame(undefined), null);
    assert.equal(parseFrame("{}"), null);
    assert.equal(parseFrame("not json"), null);
    assert.equal(parseFrame(JSON.stringify({ prices: [] })), null);
    assert.equal(parseFrame("null"), null);
  });
});

describe("the live price stream", () => {
  it("opens one connection for all subscribers and closes it when the last one leaves", () => {
    const tab = browser();
    const stream = createPriceStream(tab.deps);
    assert.equal(tab.sources.length, 0, "nobody listens yet");

    const leaveFirst = stream.subscribe(() => {});
    const leaveSecond = stream.subscribe(() => {});
    assert.equal(tab.sources.length, 1);

    leaveFirst();
    assert.equal(tab.current.closed, false);
    leaveSecond();
    assert.equal(tab.current.closed, true);
    assert.equal(tab.watchesTab, false);
  });

  it("is live once the server says ready and hands every frame to every subscriber", () => {
    const tab = browser();
    const stream = createPriceStream(tab.deps);
    const seen = [];
    const statuses = [];
    stream.onStatus(() => statuses.push(stream.isLive()));
    stream.subscribe((frame) => seen.push(["first", frame.prices[0].symbol]));
    stream.subscribe((frame) => seen.push(["second", frame.prices[0].last]));
    assert.equal(stream.isLive(), false, "an open request is not a working stream yet");

    tab.current.emit("ready", "{}");
    tab.current.emit("prices", frameOf(gold));
    tab.current.emit("prices", "garbage");

    assert.deepEqual(statuses, [true]);
    assert.deepEqual(seen, [["first", "AU"], ["second", 75]]);
  });

  it("stays quiet while the browser reconnects a dropped connection and is live again on ready", () => {
    const tab = browser();
    const stream = createPriceStream(tab.deps);
    stream.subscribe(() => {});
    tab.current.emit("ready", "{}");

    // Dropped: the browser keeps the same EventSource and reconnects by itself (readyState 0).
    tab.current.emit("error");
    assert.equal(stream.isLive(), false);
    tab.wait(SILENT_AFTER_MS * 3);
    assert.equal(tab.sources.length, 1, "no second connection next to the browser's own retry");

    tab.current.emit("ready", "{}");
    assert.equal(stream.isLive(), true);
  });

  it("opens again after a growing wait when the server refuses the stream", () => {
    const tab = browser();
    const stream = createPriceStream(tab.deps);
    stream.subscribe(() => {});

    for (const wait of [...REOPEN_AFTER_MS, REOPEN_AFTER_MS.at(-1)]) {
      // Refused (429 or 503): the browser gives up on this EventSource (readyState 2).
      const refused = tab.current;
      refused.readyState = 2;
      refused.emit("error");
      assert.equal(stream.isLive(), false);

      tab.wait(wait - 1);
      assert.equal(tab.current, refused, `not before ${wait} ms`);
      tab.wait(1);
      assert.notEqual(tab.current, refused, `a new attempt after ${wait} ms`);
    }

    // Once the server answers, the next refusal starts from the short wait again.
    tab.current.emit("ready", "{}");
    const count = tab.sources.length;
    tab.current.readyState = 2;
    tab.current.emit("error");
    tab.wait(REOPEN_AFTER_MS[0]);
    assert.equal(tab.sources.length, count + 1);
  });

  it("gives up on a connection that says nothing for 45 seconds and tries a new one", () => {
    const tab = browser();
    const stream = createPriceStream(tab.deps);
    stream.subscribe(() => {});
    const first = tab.current;
    first.emit("ready", "{}");

    // Pings keep it alive.
    tab.wait(SILENT_AFTER_MS - 1);
    first.emit("ping", "{}");
    tab.wait(SILENT_AFTER_MS - 1);
    assert.equal(stream.isLive(), true);

    tab.wait(1);
    assert.equal(stream.isLive(), false);
    assert.equal(first.closed, true);
    tab.wait(REOPEN_AFTER_MS[0]);
    assert.notEqual(tab.current, first);
  });

  it("closes while the tab is hidden and opens again when it is shown", () => {
    const tab = browser();
    const stream = createPriceStream(tab.deps);
    stream.subscribe(() => {});
    tab.current.emit("ready", "{}");

    tab.setHidden(true);
    assert.equal(tab.current.closed, true);
    assert.equal(stream.isLive(), false);
    tab.wait(SILENT_AFTER_MS * 2);
    assert.equal(tab.sources.length, 1, "nothing is opened behind a hidden tab");

    tab.setHidden(false);
    assert.equal(tab.sources.length, 2);
  });

  it("does not open in a tab that starts hidden, and never without EventSource", () => {
    const hiddenTab = browser();
    hiddenTab.setHidden(true);
    createPriceStream(hiddenTab.deps).subscribe(() => {});
    assert.equal(hiddenTab.sources.length, 0);
    hiddenTab.setHidden(false);
    assert.equal(hiddenTab.sources.length, 1);

    const oldBrowser = browser({ hasEventSource: false });
    const stream = createPriceStream(oldBrowser.deps);
    stream.subscribe(() => {});
    assert.equal(stream.isLive(), false, "the pages keep polling");
  });
});
