import { useCallback, useEffect, useRef, useState } from "react";
import { publicApiUrl } from "@/config";
import { fetchJson, isTimeout } from "@/lib/http";
import { playgroundView } from "@/services/apiDocs";
import { sessionFetch, sessionUser } from "@/services/webSession";

/** A finished HTTP exchange, as the playground shows it. */
export interface ApiResponse {
  path: string;
  status: number;
  etag: string | null;
  retryAfter: string | null;
  /** Matching records of a list answer (`X-Total-Count`); also present on CSV. */
  totalCount: string | null;
  /** Parsed JSON body, or the text of a CSV answer; a 304 becomes a short explanatory object. */
  body: unknown;
  durationMs: number;
}

type Outcome =
  | { kind: "response"; response: ApiResponse }
  | { kind: "error"; message: string };

const TIMEOUT_MS = 10_000;

/** One GET: the response whatever its status, an error sentence, or `null` once `signal` aborted it. */
async function requestApi(
  path: string,
  headers: Record<string, string>,
  signal: AbortSignal,
): Promise<Outcome | null> {
  const started = performance.now();
  // A signed-in visitor tries the keyed v1 endpoints with the session cookie instead of a key.
  const send = path.startsWith("/api/v1") && sessionUser() ? sessionFetch : fetchJson;
  try {
    const { status, headers: responseHeaders, data, text } = await send(publicApiUrl(path), {
      headers,
      cache: "no-store",
      timeoutMs: TIMEOUT_MS,
      signal,
    });
    const etag = responseHeaders.get("ETag");
    return {
      kind: "response",
      response: {
        path,
        status,
        etag,
        retryAfter: responseHeaders.get("Retry-After"),
        totalCount: responseHeaders.get("X-Total-Count"),
        body: playgroundView(status, etag, data ?? text),
        durationMs: Math.round(performance.now() - started),
      },
    };
  } catch (error) {
    if (signal.aborted) return null;
    return {
      kind: "error",
      message: isTimeout(error)
        ? "10 saniye içinde yanıt gelmedi."
        : "Sunucuya ulaşılamadı.",
    };
  }
}

/**
 * Sends GET requests to the API for the playgrounds. Loads `initialPath` on
 * mount, or waits for `send` when it is null; `send` replaces any request still in flight. Never show an earlier response
 * next to a new query.
 */
export function useApiRequest(initialPath: string | null) {
  const [response, setResponse] = useState<ApiResponse | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [pending, setPending] = useState(initialPath !== null);
  const [sentPath, setSentPath] = useState(initialPath);
  const inFlight = useRef<AbortController | null>(null);

  const start = useCallback(
    (path: string, headers: Record<string, string> = {}) => {
      inFlight.current?.abort();
      const controller = new AbortController();
      inFlight.current = controller;
      void requestApi(path, headers, controller.signal).then((outcome) => {
        if (!outcome || inFlight.current !== controller) return;
        setPending(false);
        if (outcome.kind === "response") {
          setResponse(outcome.response);
          setError(null);
        } else {
          setError(outcome.message);
        }
      });
    },
    [],
  );

  useEffect(() => {
    if (initialPath !== null) start(initialPath);
    // Abort whatever is in flight on unmount, including requests sent later.
    return () => inFlight.current?.abort();
  }, [initialPath, start]);

  const send = useCallback(
    (path: string, headers?: Record<string, string>) => {
      setSentPath(path);
      setError(null);
      setResponse(null);
      setPending(true);
      start(path, headers);
    },
    [start],
  );

  return { response, error, pending, send, sentPath };
}
