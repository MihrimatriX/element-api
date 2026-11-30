import { API_BASE_URL } from "../config";
import { fetchJson } from "../lib/http";
import { readStorage, removeStorage, writeStorage } from "../lib/storage";
import { SESSION_KEY, createSession } from "./session";

/**
 * The app's one web session: `createSession` wired to this browser. The rules are in
 * `session.ts`; this file only knows where the gateway is and how a tab hears of changes.
 */

/** Event fired on `window` whenever this tab signs in or out. */
const SESSION_EVENT = "element:session";
/** Web Locks name shared by every tab of the app. */
const RENEW_LOCK = "elementapi:session-renew";

const session = createSession({
  apiBase: API_BASE_URL,
  fetchJson,
  storage: { read: readStorage, write: writeStorage, remove: removeStorage },
  now: () => Date.now(),
  exclusive: (task) =>
    typeof navigator !== "undefined" && navigator.locks
      ? (navigator.locks.request(RENEW_LOCK, task) as ReturnType<typeof task>)
      : task(),
  notify: () => window.dispatchEvent(new Event(SESSION_EVENT)),
});

/** Id of the signed-in user, or `null`. */
export const sessionUser = session.user;
/** Records a sign-in the server just answered. */
export const startSession = session.start;
/** Forgets the session in this browser after the server ended it. To sign out, use `signOut`. */
export const clearSession = session.clear;
/** `fetchJson` with the session cookies, renewing the session when its access token ran out. */
export const sessionFetch = session.fetch;
/** Ends the session on the server and in this browser; `false` when the server was not reached. */
export const signOut = session.signOut;

/**
 * Calls `listener` whenever the session may have changed: this tab signed in or out,
 * or another tab did. Returns the unsubscribe function.
 */
export function onSessionChange(listener: () => void): () => void {
  const fromOtherTab = (event: StorageEvent) => {
    // `null` is storage.clear(); everything else that is not the session is someone else's key.
    if (event.key === null || event.key === SESSION_KEY) listener();
  };
  window.addEventListener(SESSION_EVENT, listener);
  window.addEventListener("storage", fromOtherTab);
  return () => {
    window.removeEventListener(SESSION_EVENT, listener);
    window.removeEventListener("storage", fromOtherTab);
  };
}
