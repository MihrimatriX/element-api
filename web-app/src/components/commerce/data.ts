import { useCallback, useEffect, useRef, useState } from "react";
import { useFallbackPolling, usePolling } from "../../hooks/usePolling";
import { usePriceStream } from "../../hooks/usePriceStream";
import {
  compoundService,
  elementService,
  orderService,
  walletService,
  type CompoundSku,
  type Holding,
  type LedgerEntry,
  type OrderRow,
  type Ticker,
} from "../../services/api";
import { applyQuotes } from "../../services/priceStream";
import {
  appendLedgerPage,
  isElementalSlug,
  isOrderNotCancellable,
  mergeLedgerHead,
  replaceOrder,
} from "./model";

const TICKER_POLL_MS = 12_000;
/** While the live stream delivers last, bid and ask, the ticker is re-read only for the 24h range, volume, sparkline and stock. */
const TICKER_RESYNC_MS = 60_000;

/**
 * Live ticker of one symbol: fetched on mount and when the symbol changes, then kept
 * current by the live price stream (last, bid, ask, 24h change) and a slow re-read for
 * the rest; without the stream it is fetched every 12 s while the tab is visible.
 * `ticker` is `null` until data for *this* symbol arrives, and a late answer for a
 * previous symbol is dropped, so it can neither show under the new name nor replace
 * the new symbol's prices.
 */
export function useTicker(symbol: string) {
  const [ticker, setTicker] = useState<Ticker | null>(null);
  /** The symbol whose answers are still wanted. */
  const wanted = useRef(symbol);

  const reload = useCallback(
    () =>
      elementService.getTicker(symbol).then(
        (answer) => {
          if (wanted.current === symbol) setTicker(answer);
        },
        () => undefined,
      ),
    [symbol],
  );

  // The polling fetches on mount and then polls with the latest `reload`; it does not
  // restart on a new symbol, so this effect fetches the new one at once.
  const live = usePriceStream((frame) =>
    setTicker((current) => (current ? applyQuotes([current], frame.prices)[0] : current)),
  );
  useFallbackPolling(reload, { live, pollMs: TICKER_POLL_MS, resyncMs: TICKER_RESYNC_MS });
  useEffect(() => {
    if (wanted.current === symbol) return;
    wanted.current = symbol;
    void reload();
  }, [symbol, reload]);

  const current =
    ticker?.symbol.toUpperCase() === symbol.toUpperCase() ? ticker : null;
  return { ticker: current, reload };
}

/** A holding with the price multiplier of its product (1 for the pure element, `null` if unknown). */
export interface HoldingRow extends Holding {
  multiplier: number | null;
}

/** Holdings request state. */
export type HoldingsState =
  | { status: "loading" }
  | { status: "error" }
  | { status: "ready"; rows: HoldingRow[] };

async function fetchHoldings(): Promise<HoldingRow[]> {
  const holdings = ((await walletService.holdings()) ?? []).filter(
    (holding) => holding.grams > 0,
  );
  const slugs = [
    ...new Set(
      holdings
        .map((holding) => holding.compoundSlug)
        .filter((slug) => !isElementalSlug(slug)),
    ),
  ];
  const multipliers = new Map(
    await Promise.all(
      slugs.map(async (slug) => {
        const multiplier = await compoundService.get(slug).then(
          (sku) => sku.priceMult,
          () => null,
        );
        return [slug, multiplier] as const;
      }),
    ),
  );
  return holdings.map((holding) => ({
    ...holding,
    multiplier: isElementalSlug(holding.compoundSlug)
      ? 1
      : (multipliers.get(holding.compoundSlug) ?? null),
  }));
}

/**
 * The signed-in user's holdings (zero-gram rows dropped) with each product's
 * multiplier, so sale previews and portfolio value use the same price as the desk.
 */
export function useHoldings(enabled: boolean) {
  const [state, setState] = useState<HoldingsState>({ status: "loading" });

  const reload = useCallback(
    () =>
      fetchHoldings().then(
        (rows) => setState({ status: "ready", rows }),
        () => setState({ status: "error" }),
      ),
    [],
  );

  useEffect(() => {
    if (enabled) void reload();
  }, [enabled, reload]);

  /** Shows the skeleton again, then reloads (for "Yeniden dene"). */
  const retry = useCallback(() => {
    setState({ status: "loading" });
    void reload();
  }, [reload]);

  return { state, reload, retry };
}

/**
 * Ledger request state. `more` is the state of the "older lines" request, kept apart so a
 * failed older page leaves the lines already shown in place.
 */
export type LedgerState =
  | { status: "loading" }
  | { status: "error" }
  | {
      status: "ready";
      rows: LedgerEntry[];
      nextCursor: string | null;
      more: "idle" | "loading" | "error";
    };

/**
 * The signed-in user's KREDI movements, newest first. Loads the first page on mount;
 * `refresh` reads the newest page again and puts new lines on top, `loadMore` adds the next
 * older page. A failed refresh keeps the lines already shown.
 */
export function useLedger(enabled: boolean) {
  const [state, setState] = useState<LedgerState>({ status: "loading" });

  const refresh = useCallback(
    () =>
      walletService.ledger().then(
        (page) =>
          setState((current) => {
            const head = { rows: page?.entries ?? [], nextCursor: page?.nextCursor ?? null };
            return current.status === "ready"
              ? { ...current, ...mergeLedgerHead(current, head) }
              : { status: "ready", ...head, more: "idle" };
          }),
        () =>
          setState((current) =>
            current.status === "ready" ? current : { status: "error" },
          ),
      ),
    [],
  );

  useEffect(() => {
    if (enabled) void refresh();
  }, [enabled, refresh]);

  /** Shows the skeleton again, then reloads (for "Yeniden dene"). */
  const retry = useCallback(() => {
    setState({ status: "loading" });
    void refresh();
  }, [refresh]);

  const loadMore = () => {
    if (state.status !== "ready" || !state.nextCursor || state.more === "loading") return;
    const cursor = state.nextCursor;
    setState({ ...state, more: "loading" });
    void walletService.ledger(cursor).then(
      (page) =>
        setState((current) => {
          // A refresh that started the list over meanwhile makes this older page a stranger to it.
          if (current.status !== "ready" || current.nextCursor !== cursor) return current;
          const older = { rows: page?.entries ?? [], nextCursor: page?.nextCursor ?? null };
          return { status: "ready", ...appendLedgerPage(current.rows, older), more: "idle" };
        }),
      () =>
        setState((current) =>
          current.status === "ready" && current.nextCursor === cursor
            ? { ...current, more: "error" }
            : current,
        ),
    );
  };

  return { state, refresh, retry, loadMore };
}

/** Orders request state. */
export type OrdersState =
  | { status: "loading" }
  | { status: "error" }
  | { status: "ready"; rows: OrderRow[] };

/**
 * The signed-in user's orders, polled every `pollMs` while the tab is visible so saga
 * steps show up as they happen. `onUpdate` runs after each successful poll and after a
 * cancel (the shop refreshes the wallet there). A failed poll keeps the last good list.
 */
export function useOrders(
  enabled: boolean,
  pollMs: number,
  onUpdate?: () => void,
) {
  const [state, setState] = useState<OrdersState>({ status: "loading" });

  const reload = () =>
    orderService.list().then(
      (rows) => {
        setState({ status: "ready", rows: rows ?? [] });
        onUpdate?.();
      },
      () =>
        setState((current) =>
          current.status === "ready" ? current : { status: "error" },
        ),
    );
  usePolling(reload, pollMs, { enabled });

  /** Puts a just-submitted order at the top without waiting for the next poll. */
  const upsert = (order: OrderRow) =>
    setState((current) => ({
      status: "ready",
      rows: [
        order,
        ...(current.status === "ready" ? current.rows : []).filter(
          (row) => row.id !== order.id,
        ),
      ],
    }));

  /**
   * Cancels `order` and shows the stopped order in its row at once. Resolves `false` when
   * the order had already left for shipment: the list is read again so the row shows where
   * the order really is. Any other failure rejects and leaves the list as it was.
   */
  const cancel = async (order: OrderRow): Promise<boolean> => {
    try {
      const stopped = await orderService.cancel(order.id);
      setState((current) =>
        current.status === "ready"
          ? { status: "ready", rows: replaceOrder(current.rows, stopped) }
          : current,
      );
      onUpdate?.();
      return true;
    } catch (error) {
      if (!isOrderNotCancellable(error)) throw error;
      await reload();
      return false;
    }
  };

  return { state, reload, upsert, cancel };
}

/** Answer to one catalogue request, tagged with the request it belongs to. */
interface CatalogResult {
  requestKey: string;
  /** `null` when the request failed. */
  skus: CompoundSku[] | null;
}

/**
 * Shop products of one element (or all with `null`). `status` stays "loading" until the
 * answer for the *current* filter arrives, so switching elements never shows the old grid.
 * `requestKey` changes with every new request; `retry` asks again after an error.
 */
export function useCatalog(elementSymbol: string | null) {
  const [attempt, setAttempt] = useState(0);
  const requestKey = `${elementSymbol ?? "all"}#${attempt}`;
  const [result, setResult] = useState<CatalogResult>({ requestKey: "", skus: null });

  useEffect(() => {
    let active = true;
    compoundService.all({ element: elementSymbol ?? undefined }).then(
      (skus) => {
        if (active) setResult({ requestKey, skus });
      },
      () => {
        if (active) setResult({ requestKey, skus: null });
      },
    );
    return () => {
      active = false;
    };
  }, [elementSymbol, requestKey]);

  let status: "loading" | "error" | "ready" = "ready";
  if (result.requestKey !== requestKey) status = "loading";
  else if (result.skus === null) status = "error";

  return {
    status,
    skus: status === "ready" ? (result.skus ?? []) : [],
    requestKey,
    retry: () => setAttempt((count) => count + 1),
  };
}
