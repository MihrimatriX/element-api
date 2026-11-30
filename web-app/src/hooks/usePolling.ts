import { useEffect, useEffectEvent, useRef } from "react";

interface PollingOptions {
  /** Polling runs only while true. Default `true`. */
  enabled?: boolean;
}

/**
 * Calls `callback` now and then every `intervalMs` while the tab is visible.
 * Hidden tabs pause the timer; when the tab comes back the callback runs at once
 * so the data catches up. The latest callback is always used without restarting the timer.
 */
export function usePolling(
  callback: () => void,
  intervalMs: number,
  { enabled = true }: PollingOptions = {},
): void {
  const tick = useEffectEvent(callback);

  useEffect(() => {
    if (!enabled) return;
    let timer: number | undefined;
    const start = () => {
      tick();
      timer = window.setInterval(() => tick(), intervalMs);
    };
    const stop = () => window.clearInterval(timer);
    const onVisibilityChange = () => {
      stop();
      if (!document.hidden) start();
    };

    if (!document.hidden) start();
    document.addEventListener("visibilitychange", onVisibilityChange);
    return () => {
      stop();
      document.removeEventListener("visibilitychange", onVisibilityChange);
    };
  }, [enabled, intervalMs]);
}

interface FallbackPollingOptions {
  /** True while something else (the live price stream) keeps the data current. */
  live: boolean;
  /** Pace while not live. */
  pollMs: number;
  /** Pace while live: often enough to pick up what the stream does not carry. */
  resyncMs: number;
}

/**
 * Polls like `usePolling` every `pollMs`, but while `live` is true the callback runs
 * only once per `resyncMs`. Going live does not trigger a call (the data was just read),
 * and losing the stream costs at most one `pollMs` before polling takes over again.
 */
export function useFallbackPolling(
  callback: () => void,
  { live, pollMs, resyncMs }: FallbackPollingOptions,
): void {
  const lastRun = useRef(0);

  usePolling(() => {
    const now = Date.now();
    if (live && now - lastRun.current < resyncMs) return;
    lastRun.current = now;
    callback();
  }, pollMs);
}
