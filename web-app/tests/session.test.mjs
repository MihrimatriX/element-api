import assert from "node:assert/strict";
import { describe, it } from "node:test";

const { createSession, SESSION_KEY, LEGACY_CREDENTIAL_KEYS } = await import(
  "../src/services/session.ts"
);

const API = "/api/v1";
const REFRESH = `${API}/auth/session/refresh`;
const LOGOUT = `${API}/auth/session/logout`;
const USER = "7f9c0f5e-1c0a-4c55-9d0e-3b6a1c2d4e5f";

function response(status, data = null) {
  return { ok: status >= 200 && status < 300, status, headers: new Headers(), data, text: "" };
}

function answer({ userId = USER, expiresInSeconds = 900, sessionExpiresAt } = {}) {
  return {
    userId,
    expiresInSeconds,
    sessionExpiresAt: sessionExpiresAt ?? new Date(Date.UTC(2027, 0, 1)).toISOString(),
  };
}

/**
 * A browser for one tab: storage in a Map, a clock that moves only when told, and a fetch
 * that answers from `routes` (url -> function returning a response or throwing) and logs
 * every call. `exclusive` counts how often the cross-tab lock was taken.
 */
function makeBrowser({ routes = {}, storage = new Map(), blocked = false } = {}) {
  const calls = [];
  let time = Date.UTC(2026, 10, 30, 12);
  let notified = 0;
  let locked = 0;
  const deps = {
    apiBase: API,
    fetchJson: async (url, request = {}) => {
      calls.push({ url, ...request });
      const route = routes[url];
      if (!route) throw new Error(`unexpected request ${url}`);
      return route(request, calls);
    },
    storage: {
      read: (key) => (blocked ? null : (storage.get(key) ?? null)),
      write: (key, value) => {
        if (blocked) return false;
        storage.set(key, value);
        return true;
      },
      remove: (key) => {
        if (blocked) return false;
        storage.delete(key);
        return true;
      },
    },
    now: () => time,
    exclusive: async (task) => {
      locked += 1;
      return task();
    },
    notify: () => {
      notified += 1;
    },
  };
  return {
    deps,
    calls,
    storage,
    tick: (ms) => {
      time += ms;
    },
    get notified() {
      return notified;
    },
    get locked() {
      return locked;
    },
  };
}

describe("createSession", () => {
  it("removes the JWT and API key an earlier version kept in storage", () => {
    const storage = new Map([
      ["token", "eyJ.old.jwt"],
      ["apiKey", "ele_live_old"],
      ["theme", "dark"],
    ]);
    createSession(makeBrowser({ storage }).deps);
    for (const key of LEGACY_CREDENTIAL_KEYS) assert.equal(storage.has(key), false);
    assert.equal(storage.get("theme"), "dark");
  });

  it("start keeps who and until when, and nothing that grants access", () => {
    const browser = makeBrowser();
    const session = createSession(browser.deps);
    assert.equal(session.user(), null);

    session.start({ ...answer(), token: "eyJ.should.not.stay" });

    assert.equal(session.user(), USER);
    assert.equal(browser.notified, 1);
    const note = JSON.parse(browser.storage.get(SESSION_KEY));
    assert.deepEqual(Object.keys(note).sort(), ["accessUntil", "sessionUntil", "userId"]);
    assert.equal(note.accessUntil, browser.deps.now() + 900_000);
    assert.ok(![...browser.storage.values()].some((value) => value.includes("eyJ")));
  });

  it("forgets a session whose end has passed", () => {
    const browser = makeBrowser();
    const session = createSession(browser.deps);
    session.start(answer({ sessionExpiresAt: new Date(browser.deps.now() + 60_000).toISOString() }));
    browser.tick(61_000);
    assert.equal(session.user(), null);
  });

  it("works for one page load when storage is blocked", () => {
    const browser = makeBrowser({ blocked: true });
    const session = createSession(browser.deps);
    session.start(answer());
    assert.equal(session.user(), USER);
    session.clear();
    assert.equal(session.user(), null);
  });

  it("sends the cookies and no Authorization header", async () => {
    const browser = makeBrowser({ routes: { [`${API}/me/wallet`]: () => response(200, { balanceElx: 1 }) } });
    const session = createSession(browser.deps);
    session.start(answer());

    const result = await session.fetch(`${API}/me/wallet`, { method: "GET", headers: { Accept: "application/json" } });

    assert.equal(result.status, 200);
    assert.equal(browser.calls.length, 1);
    assert.equal(browser.calls[0].credentials, "include");
    assert.equal(browser.calls[0].headers.Authorization, undefined);
  });

  it("renews before a request when the access token is about to run out", async () => {
    const browser = makeBrowser({
      routes: {
        [REFRESH]: () => response(200, answer()),
        [`${API}/orders`]: () => response(200, []),
      },
    });
    const session = createSession(browser.deps);
    session.start(answer({ expiresInSeconds: 900 }));
    browser.tick(895_000);

    await session.fetch(`${API}/orders`);

    assert.deepEqual(browser.calls.map((call) => call.url), [REFRESH, `${API}/orders`]);
    assert.equal(browser.calls[0].method, "POST");
    assert.equal(browser.calls[0].credentials, "include");
    assert.equal(browser.locked, 1);
  });

  it("renews once after a 401 and sends the request again", async () => {
    let orders = 0;
    const browser = makeBrowser({
      routes: {
        [REFRESH]: () => response(200, answer()),
        [`${API}/orders`]: () => response(++orders === 1 ? 401 : 200, []),
      },
    });
    const session = createSession(browser.deps);
    session.start(answer());

    const result = await session.fetch(`${API}/orders`);

    assert.equal(result.status, 200);
    assert.deepEqual(browser.calls.map((call) => call.url), [`${API}/orders`, REFRESH, `${API}/orders`]);
  });

  it("does not renew twice for one request", async () => {
    const browser = makeBrowser({
      routes: {
        [REFRESH]: () => response(200, answer()),
        [`${API}/orders`]: () => response(401),
      },
    });
    const session = createSession(browser.deps);
    session.start(answer());
    browser.tick(899_000);

    const result = await session.fetch(`${API}/orders`);

    assert.equal(result.status, 401);
    assert.deepEqual(browser.calls.map((call) => call.url), [REFRESH, `${API}/orders`]);
  });

  it("ends the session when the server refuses to renew it", async () => {
    const browser = makeBrowser({
      routes: {
        [REFRESH]: () => response(401),
        [`${API}/orders`]: () => response(401),
      },
    });
    const session = createSession(browser.deps);
    session.start(answer());

    const result = await session.fetch(`${API}/orders`);

    assert.equal(result.status, 401);
    assert.equal(session.user(), null);
    assert.equal(browser.storage.has(SESSION_KEY), false);
  });

  it("keeps the session when the renewal could not reach the server", async () => {
    const browser = makeBrowser({
      routes: {
        [REFRESH]: () => {
          throw new TypeError("Failed to fetch");
        },
        [`${API}/orders`]: () => response(401),
      },
    });
    const session = createSession(browser.deps);
    session.start(answer());

    await session.fetch(`${API}/orders`);

    assert.equal(session.user(), USER);
  });

  it("shares one renewal between requests of the same tab", async () => {
    let release;
    const gate = new Promise((resolve) => {
      release = resolve;
    });
    const browser = makeBrowser({
      routes: {
        [REFRESH]: async () => {
          await gate;
          return response(200, answer());
        },
        [`${API}/a`]: () => response(200),
        [`${API}/b`]: () => response(200),
      },
    });
    const session = createSession(browser.deps);
    session.start(answer());
    browser.tick(899_000);

    const both = Promise.all([session.fetch(`${API}/a`), session.fetch(`${API}/b`)]);
    release();
    await both;

    assert.equal(browser.calls.filter((call) => call.url === REFRESH).length, 1);
  });

  it("uses another tab's renewal instead of spending the refresh token again", async () => {
    const storage = new Map();
    const browser = makeBrowser({ storage, routes: { [`${API}/orders`]: () => response(200) } });
    const session = createSession(browser.deps);
    session.start(answer());
    browser.tick(899_000);
    // The other tab renewed while this one waited for the lock.
    browser.deps.exclusive = async (task) => {
      const renewed = JSON.parse(storage.get(SESSION_KEY));
      storage.set(SESSION_KEY, JSON.stringify({ ...renewed, accessUntil: browser.deps.now() + 900_000 }));
      return task();
    };

    await session.fetch(`${API}/orders`);

    assert.deepEqual(browser.calls.map((call) => call.url), [`${API}/orders`]);
  });

  it("does not resend a request when another user signed in meanwhile", async () => {
    const browser = makeBrowser({ routes: { [`${API}/orders`]: () => response(401), [REFRESH]: () => response(200, answer()) } });
    const session = createSession(browser.deps);
    session.start(answer());
    browser.deps.fetchJson = async (url, request) => {
      browser.calls.push({ url, ...request });
      session.start(answer({ userId: "someone-else" }));
      return response(401);
    };

    const result = await session.fetch(`${API}/orders`);

    assert.equal(result.status, 401);
    assert.equal(browser.calls.length, 1);
  });

  it("a visitor without a session gets a plain request and no renewal", async () => {
    const browser = makeBrowser({ routes: { [`${API}/orders`]: () => response(401) } });
    const session = createSession(browser.deps);

    const result = await session.fetch(`${API}/orders`);

    assert.equal(result.status, 401);
    assert.deepEqual(browser.calls.map((call) => call.url), [`${API}/orders`]);
  });

  it("signOut forgets the session at once and tells the server", async () => {
    const browser = makeBrowser({ routes: { [LOGOUT]: () => response(204) } });
    const session = createSession(browser.deps);
    session.start(answer());

    const told = session.signOut();
    assert.equal(session.user(), null);

    assert.equal(await told, true);
    assert.equal(browser.calls[0].method, "POST");
    assert.equal(browser.calls[0].credentials, "include");
  });

  it("signOut reports when the server could not be reached", async () => {
    const browser = makeBrowser({
      routes: {
        [LOGOUT]: () => {
          throw new TypeError("Failed to fetch");
        },
      },
    });
    const session = createSession(browser.deps);
    session.start(answer());

    assert.equal(await session.signOut(), false);
    assert.equal(session.user(), null);
  });

  it("ignores a renewal answer it does not understand", async () => {
    const browser = makeBrowser({
      routes: {
        [REFRESH]: () => response(200, { token: "x" }),
        [`${API}/orders`]: () => response(401),
      },
    });
    const session = createSession(browser.deps);
    session.start(answer());

    assert.equal(await session.renew(), false);
    assert.equal(session.user(), USER);
  });
});
