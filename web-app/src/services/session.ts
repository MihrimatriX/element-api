import type { JsonRequest, JsonResponse } from "../lib/http.ts";

/**
 * The web session as the browser sees it (ADR 0009). The credentials are two httpOnly cookies
 * that identity-service sets and no script can read: a short-lived access token and a refresh
 * token. What this module keeps is a note that says who is signed in and until when, so the
 * page can draw itself without asking the server, and so other tabs hear about a sign-in or a
 * sign-out. The note is not a credential: copying it gives nobody access.
 *
 * `createSession` holds the rules and gets the browser handed in, so they run under node:test.
 * The app's one session is wired up in `webSession.ts`.
 */

/** localStorage key of the note. */
export const SESSION_KEY = "elementapi:session";

/**
 * Keys an earlier version of the app kept a JWT and an API key under. They are removed
 * whenever the session is touched, so no credential of that kind stays behind in a browser.
 */
export const LEGACY_CREDENTIAL_KEYS = ["token", "apiKey"] as const;

/** Renew this long before the access token runs out, not after a request has already failed. */
const RENEW_MARGIN_MS = 10_000;
/**
 * Shorter than the 10 seconds in which identity-service still answers a token that it has
 * already replaced: when the answer to a renewal is lost, the next try must fall inside them,
 * or the server takes the old token for a stolen one and ends the session.
 */
const RENEW_TIMEOUT_MS = 5_000;
const SIGN_OUT_TIMEOUT_MS = 5_000;

/** What sign-in and renewal answer with; the tokens themselves travel in cookies. */
export interface SessionAnswer {
  userId: string;
  /** Seconds until the access token runs out. */
  expiresInSeconds: number;
  /** When the session ends unless it is renewed before (ISO 8601, UTC). */
  sessionExpiresAt: string;
}

/** The stored note. Times are epoch milliseconds. */
interface SessionNote {
  userId: string;
  /** This browser's clock when the access token runs out. */
  accessUntil: number;
  /** When the session ends unless it is renewed before. */
  sessionUntil: number;
}

/** The browser, as much of it as the session needs. */
export interface SessionDeps {
  /** Gateway base of the account API, e.g. "/api/v1". */
  apiBase: string;
  fetchJson: <T = unknown>(url: string, request?: JsonRequest) => Promise<JsonResponse<T>>;
  /** localStorage with failures reported instead of thrown (lib/storage). */
  storage: {
    read: (key: string) => string | null;
    write: (key: string, value: string) => boolean;
    remove: (key: string) => boolean;
  };
  now: () => number;
  /**
   * Runs `task` while no other tab of this browser runs one (Web Locks). Tabs share the
   * cookies, and a refresh token works once: two tabs renewing at the same moment would
   * otherwise race for it. Without Web Locks it just runs the task; the server lets the
   * loser of such a race through for a few seconds.
   */
  exclusive: <T>(task: () => Promise<T>) => Promise<T>;
  /** Tells this tab's listeners that someone signed in or out. */
  notify: () => void;
}

function isSessionAnswer(value: unknown): value is SessionAnswer {
  if (typeof value !== "object" || value === null) return false;
  const answer = value as Partial<SessionAnswer>;
  return (
    typeof answer.userId === "string" &&
    answer.userId.length > 0 &&
    typeof answer.expiresInSeconds === "number" &&
    answer.expiresInSeconds > 0 &&
    typeof answer.sessionExpiresAt === "string" &&
    Number.isFinite(Date.parse(answer.sessionExpiresAt))
  );
}

function parseNote(raw: string | null): SessionNote | null {
  if (!raw) return null;
  try {
    const note = JSON.parse(raw) as Partial<SessionNote> | null;
    return note &&
      typeof note.userId === "string" &&
      typeof note.accessUntil === "number" &&
      typeof note.sessionUntil === "number"
      ? { userId: note.userId, accessUntil: note.accessUntil, sessionUntil: note.sessionUntil }
      : null;
  } catch {
    return null;
  }
}

/** The session of one browser tab. */
export function createSession(deps: SessionDeps) {
  // Where the note lives when storage is blocked: the session then lasts until the page is reloaded.
  let memoryNote: SessionNote | null = null;
  let renewing: Promise<boolean> | null = null;

  function forgetLegacyCredentials() {
    for (const key of LEGACY_CREDENTIAL_KEYS) deps.storage.remove(key);
  }

  function readNote(): SessionNote | null {
    const note = parseNote(deps.storage.read(SESSION_KEY)) ?? memoryNote;
    return note && note.sessionUntil > deps.now() ? note : null;
  }

  function writeNote(answer: SessionAnswer) {
    const note: SessionNote = {
      userId: answer.userId,
      // Counted on this browser's clock from now, so a clock that is off does not matter.
      accessUntil: deps.now() + answer.expiresInSeconds * 1000,
      sessionUntil: Date.parse(answer.sessionExpiresAt),
    };
    memoryNote = deps.storage.write(SESSION_KEY, JSON.stringify(note)) ? null : note;
  }

  /** Id of the signed-in user, or `null`. Reads the note only; the server has the last word. */
  function user(): string | null {
    return readNote()?.userId ?? null;
  }

  /** Records a sign-in the server just answered. */
  function start(answer: SessionAnswer) {
    forgetLegacyCredentials();
    writeNote(answer);
    deps.notify();
  }

  /**
   * Forgets the session in this browser, for when the server said it is over (a 401 that a
   * renewal could not fix, a new password, a deleted account). The cookies are the server's
   * to remove; to sign out, use `signOut`.
   */
  function clear() {
    forgetLegacyCredentials();
    memoryNote = null;
    deps.storage.remove(SESSION_KEY);
    deps.notify();
  }

  async function renewOnce(): Promise<boolean> {
    const seen = readNote();
    if (!seen) return false;
    return deps.exclusive(async () => {
      const current = readNote();
      // Another tab signed out while this one waited its turn.
      if (!current) return false;
      // Another tab renewed, or signed in again, while this one waited: its cookies are ours too.
      const changed =
        current.userId !== seen.userId || current.accessUntil !== seen.accessUntil;
      if (changed && current.accessUntil - deps.now() > RENEW_MARGIN_MS) return true;

      let response: JsonResponse<unknown>;
      try {
        response = await deps.fetchJson(`${deps.apiBase}/auth/session/refresh`, {
          method: "POST",
          credentials: "include",
          timeoutMs: RENEW_TIMEOUT_MS,
        });
      } catch {
        // Offline or timed out: the session may be fine, so it stays. The caller's own request fails.
        return false;
      }
      if (response.status === 401) {
        clear();
        return false;
      }
      if (!response.ok || !isSessionAnswer(response.data)) return false;
      writeNote(response.data);
      return true;
    });
  }

  /**
   * Trades the refresh cookie for new cookies. Resolves `true` when the session is good to
   * use again. A 401 means it is over and clears it; any other failure leaves it alone.
   * Callers in this tab that ask at the same time share one request.
   */
  function renew(): Promise<boolean> {
    renewing ??= renewOnce().finally(() => {
      renewing = null;
    });
    return renewing;
  }

  /**
   * `fetchJson` for a signed-in call. The cookies go along; an access token that is about to
   * run out is renewed first, and one that the server refuses (401) is renewed and the
   * request sent once more. A 401 that reaches the caller means the user is signed out. A
   * visitor without a session gets a plain request.
   */
  async function send<T = unknown>(url: string, request: JsonRequest = {}): Promise<JsonResponse<T>> {
    const withCookies: JsonRequest = { ...request, credentials: "include" };
    const before = readNote();
    let renewed = false;
    if (before && before.accessUntil - deps.now() <= RENEW_MARGIN_MS) renewed = await renew();

    const response = await deps.fetchJson<T>(url, withCookies);
    // Renewing twice for one request would only spend a second refresh token on the same answer.
    if (response.status !== 401 || !before || renewed) return response;
    // Signed out, or signed in as someone else, while the request was under way.
    if (user() !== before.userId) return response;
    if (!(await renew())) return response;
    return deps.fetchJson<T>(url, withCookies);
  }

  /**
   * Signs out: this browser forgets the session at once and the server is asked to end it and
   * remove the cookies. Resolves `false` when the server could not be reached; the cookies
   * are then still in the browser until they run out.
   */
  async function signOut(): Promise<boolean> {
    const told = deps
      .fetchJson(`${deps.apiBase}/auth/session/logout`, {
        method: "POST",
        credentials: "include",
        timeoutMs: SIGN_OUT_TIMEOUT_MS,
      })
      .then(
        (response) => response.ok,
        () => false,
      );
    clear();
    return told;
  }

  forgetLegacyCredentials();
  return { user, start, clear, renew, fetch: send, signOut };
}

/**
 * Turns a `returnTo` query value into a same-origin path, or `fallback`.
 * Parses like the browser does, so "/\\t/evil.com" (which strips to
 * "//evil.com") is rejected. So is "/.//evil.com": its dot segment collapses
 * to the path "//evil.com", which the router cannot pushState and therefore
 * hands to location.assign as a protocol-relative URL.
 */
export function safeReturnTo(
  value: string | null,
  fallback = "/collection",
): string {
  if (!value?.startsWith("/")) return fallback;
  try {
    const url = new URL(value, window.location.origin);
    const path = url.pathname + url.search + url.hash;
    return url.origin === window.location.origin && !path.startsWith("//")
      ? path
      : fallback;
  } catch {
    return fallback;
  }
}
