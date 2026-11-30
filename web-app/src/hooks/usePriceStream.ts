import { useEffect, useEffectEvent, useSyncExternalStore } from "react";
import { API_BASE_URL } from "../config";
import { createPriceStream, type PriceFrame } from "../services/priceStream";

/** One connection per tab, shared by every component that follows prices. */
const stream = createPriceStream({
  open:
    typeof EventSource === "undefined"
      ? null
      : () => new EventSource(`${API_BASE_URL}/market/stream`),
  isHidden: () => document.hidden,
  onVisibilityChange: (listener) => {
    document.addEventListener("visibilitychange", listener);
    return () => document.removeEventListener("visibilitychange", listener);
  },
  setTimer: (callback, ms) => window.setTimeout(callback, ms),
  clearTimer: (timer) => window.clearTimeout(timer as number | undefined),
});

/**
 * Follows the live price stream while the component is mounted and the tab is visible.
 * `onFrame` runs for every price change (the latest callback is always used). Returns
 * whether the stream is live: while it is not, keep polling at the usual pace; while it
 * is, a slow poll is enough to pick up what the stream does not carry (stock, 24h range).
 */
export function usePriceStream(onFrame: (frame: PriceFrame) => void): boolean {
  const handleFrame = useEffectEvent(onFrame);

  useEffect(() => stream.subscribe((frame) => handleFrame(frame)), []);

  return useSyncExternalStore(stream.onStatus, stream.isLive, () => false);
}
