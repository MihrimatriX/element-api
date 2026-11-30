/**
 * Live prices from `GET /market/stream` (Server-Sent Events). The stream carries
 * changes only, so a page still reads the board once and then applies each frame
 * to what it shows. No React and no browser globals here: the connection, the tab
 * visibility and the timers are passed in, so the rules are easy to test.
 */

/** One element's quote in a `prices` event: the quote fields of a board row. */
export interface PriceQuote {
  symbol: string;
  last: number;
  change24hPct: number | null;
  bid: number;
  ask: number;
}

/** The body of one `prices` event: the prices that changed together. */
export interface PriceFrame {
  changedAt: string;
  prices: PriceQuote[];
}

/** Anything that shows the quote fields: a board row, a mover, the ticker. */
interface Quoted {
  symbol: string;
  last: number;
  bid: number;
  ask: number;
  change24hPct: number | null;
}

/** Anything that shows a last price per gram: an element of the catalogue. */
interface Priced {
  symbol: string;
  currentPrice?: number;
  pricePerGram?: number;
}

function quotesBySymbol(quotes: readonly PriceQuote[]): Map<string, PriceQuote> {
  return new Map(quotes.map((quote) => [quote.symbol.toUpperCase(), quote]));
}

/**
 * `rows` with the quote fields of every row named in `quotes` replaced. Symbols match
 * without regard to case. Returns the same array when no row is named, so a frame
 * about other elements does not re-render the list.
 */
export function applyQuotes<Row extends Quoted>(
  rows: readonly Row[],
  quotes: readonly PriceQuote[],
): Row[] {
  const bySymbol = quotesBySymbol(quotes);
  let changed = false;
  const next = rows.map((row) => {
    const quote = bySymbol.get(row.symbol.toUpperCase());
    if (!quote) return row;
    changed = true;
    return {
      ...row,
      last: quote.last,
      bid: quote.bid,
      ask: quote.ask,
      change24hPct: quote.change24hPct,
    };
  });
  return changed ? next : (rows as Row[]);
}

/** `elements` with the last price of every element named in `quotes`; the same array when none is. */
export function applyElementPrices<Element extends Priced>(
  elements: readonly Element[],
  quotes: readonly PriceQuote[],
): Element[] {
  const bySymbol = quotesBySymbol(quotes);
  let changed = false;
  const next = elements.map((element) => {
    const quote = bySymbol.get(element.symbol.toUpperCase());
    if (!quote) return element;
    changed = true;
    return { ...element, currentPrice: quote.last, pricePerGram: quote.last };
  });
  return changed ? next : (elements as Element[]);
}

function isNumber(value: unknown): value is number {
  return typeof value === "number" && Number.isFinite(value);
}

function toQuote(value: unknown): PriceQuote | null {
  if (typeof value !== "object" || value === null) return null;
  const { symbol, last, bid, ask, change24hPct } = value as Record<string, unknown>;
  if (typeof symbol !== "string" || symbol === "") return null;
  if (!isNumber(last) || !isNumber(bid) || !isNumber(ask)) return null;
  return { symbol, last, bid, ask, change24hPct: isNumber(change24hPct) ? change24hPct : null };
}

/**
 * Reads the data of a `prices` event. Quotes that are not usable are dropped;
 * `null` when the text is not a frame at all or no quote is left.
 */
export function parseFrame(data: string | undefined): PriceFrame | null {
  let body: unknown;
  try {
    body = JSON.parse(data ?? "");
  } catch {
    return null;
  }
  if (typeof body !== "object" || body === null) return null;
  const { changedAt, prices } = body as Record<string, unknown>;
  if (!Array.isArray(prices)) return null;
  const quotes = prices.map(toQuote).filter((quote) => quote !== null);
  if (quotes.length === 0) return null;
  return { changedAt: typeof changedAt === "string" ? changedAt : "", prices: quotes };
}

/** The part of the browser's `EventSource` the stream uses. */
export interface StreamSource {
  readonly readyState: number;
  addEventListener(type: string, listener: (event: { data?: string }) => void): void;
  close(): void;
}

/** What the stream needs from the browser. */
export interface PriceStreamDeps {
  /** Opens the connection; `null` when the browser has no `EventSource`. */
  open: (() => StreamSource) | null;
  /** True while the tab is hidden. The stream is closed then, like polling pauses. */
  isHidden: () => boolean;
  /** Calls `listener` whenever the tab is shown or hidden; returns the unsubscribe. */
  onVisibilityChange: (listener: () => void) => () => void;
  setTimer: (callback: () => void, ms: number) => unknown;
  clearTimer: (timer: unknown) => void;
}

/** Live prices shared by every component of a tab. */
export interface PriceStream {
  /** Receives every frame while subscribed. The first subscriber opens the connection, the last one closes it. */
  subscribe: (listener: (frame: PriceFrame) => void) => () => void;
  /** Calls `listener` whenever `isLive` changes; returns the unsubscribe. */
  onStatus: (listener: () => void) => () => void;
  /** True while the connection is open and the server was heard from recently. */
  isLive: () => boolean;
}

/** `EventSource.CLOSED`: the browser gave up (the server refused) and will not reconnect by itself. */
const SOURCE_CLOSED = 2;

/**
 * The server sends a frame every 15 s or a ping after 20 quiet seconds. Hearing nothing
 * for this long means the connection is dead although nothing reported an error.
 */
export const SILENT_AFTER_MS = 45_000;

/**
 * Waits before opening again after the server refused the stream (429 too many open
 * streams, 503 full) or went silent: the first, the second and every later attempt.
 */
export const REOPEN_AFTER_MS = [10_000, 30_000, 60_000];

/**
 * One connection for all subscribers of a tab. It is open only while someone is
 * subscribed and the tab is visible. A dropped connection is reopened by the browser;
 * a refused or silent one is reopened here after a growing wait. While `isLive` is
 * false the pages poll as before, so the stream is an improvement, never a requirement.
 */
export function createPriceStream(deps: PriceStreamDeps): PriceStream {
  const frameListeners = new Set<(frame: PriceFrame) => void>();
  const statusListeners = new Set<() => void>();
  let source: StreamSource | null = null;
  let live = false;
  let failures = 0;
  let silenceTimer: unknown;
  let reopenTimer: unknown;
  let stopWatchingTab: (() => void) | null = null;

  const setLive = (next: boolean) => {
    if (live === next) return;
    live = next;
    statusListeners.forEach((listener) => listener());
  };

  const close = () => {
    deps.clearTimer(silenceTimer);
    deps.clearTimer(reopenTimer);
    source?.close();
    source = null;
    setLive(false);
  };

  const reopenLater = () => {
    close();
    const wait = REOPEN_AFTER_MS[Math.min(failures, REOPEN_AFTER_MS.length - 1)];
    failures += 1;
    reopenTimer = deps.setTimer(open, wait);
  };

  const expectAnEvent = () => {
    deps.clearTimer(silenceTimer);
    silenceTimer = deps.setTimer(reopenLater, SILENT_AFTER_MS);
  };

  /** Any event from the server: the connection works. */
  const heard = () => {
    failures = 0;
    setLive(true);
    expectAnEvent();
  };

  function open() {
    if (source || !deps.open || frameListeners.size === 0 || deps.isHidden()) return;
    const opened = deps.open();
    source = opened;
    opened.addEventListener("ready", heard);
    opened.addEventListener("ping", heard);
    opened.addEventListener("prices", (event) => {
      heard();
      const frame = parseFrame(event.data);
      if (frame) frameListeners.forEach((listener) => listener(frame));
    });
    opened.addEventListener("error", () => {
      if (source !== opened) return;
      if (opened.readyState === SOURCE_CLOSED) {
        reopenLater();
        return;
      }
      // The browser is reconnecting by itself; "ready" on the same source makes it live again.
      deps.clearTimer(silenceTimer);
      setLive(false);
    });
    expectAnEvent();
  }

  const followTab = () => {
    if (deps.isHidden()) close();
    else open();
  };

  return {
    subscribe(listener) {
      frameListeners.add(listener);
      if (frameListeners.size === 1) stopWatchingTab = deps.onVisibilityChange(followTab);
      open();
      return () => {
        frameListeners.delete(listener);
        if (frameListeners.size > 0) return;
        stopWatchingTab?.();
        stopWatchingTab = null;
        failures = 0;
        close();
      };
    },
    onStatus(listener) {
      statusListeners.add(listener);
      return () => {
        statusListeners.delete(listener);
      };
    },
    isLive: () => live,
  };
}
