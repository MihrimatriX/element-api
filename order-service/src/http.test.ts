import assert from "node:assert/strict";
import { describe, it } from "node:test";
import express from "express";
import { asyncRouter, httpErrorHandler, problem } from "./http.js";
import { withServer } from "./testing/server.js";

const PROBLEM_JSON = "application/problem+json; charset=utf-8";

describe("errors over HTTP", () => {
  const app = express();
  app.use(express.json({ limit: "1kb" }));
  const router = asyncRouter();
  router.get("/refused", async (_req, res) => problem(res, 409, "Taken.", { reason: "TAKEN" }));
  router.get("/rejects", async () => {
    throw new Error("private database detail");
  });
  router.get("/throws", () => {
    throw new Error("private database detail");
  });
  router.get("/items/:id", async (_req, res) => res.json({ ok: true }));
  router.post("/items", async (_req, res) => res.json({ ok: true }));
  app.use(router);
  app.use(httpErrorHandler);

  const answerOf = async (url: string, init?: RequestInit) => {
    const response = await fetch(url, init);
    const { status, headers } = response;
    return { status, type: headers.get("content-type"), retryAfter: headers.get("retry-after"), body: await response.json() };
  };

  it("are problem+json, with the older `error` field beside `detail`", () =>
    withServer(app, async (base) => {
      assert.deepEqual(await answerOf(`${base}/refused`), {
        status: 409,
        type: PROBLEM_JSON,
        retryAfter: null,
        body: {
          type: "https://httpstatuses.com/409",
          title: "Conflict",
          status: 409,
          detail: "Taken.",
          error: "Taken.",
          reason: "TAKEN",
        },
      });
    }));

  it("become a 503 that says when to come back when a handler throws, async or not, and the process lives on", () =>
    withServer(app, async (base) => {
      const detail = "The data cannot be read or changed right now. Try again in a few seconds.";
      for (const path of ["/rejects", "/throws"]) {
        assert.deepEqual(await answerOf(base + path), {
          status: 503,
          type: PROBLEM_JSON,
          retryAfter: "5",
          body: { type: "https://httpstatuses.com/503", title: "Service Unavailable", status: 503, detail, error: detail },
        });
      }
      assert.equal((await answerOf(`${base}/items/1`)).status, 200);
    }));

  it("keep the client's own mistakes 4xx, so nobody retries them", () =>
    withServer(app, async (base) => {
      const post = (body: string) =>
        answerOf(`${base}/items`, { method: "POST", headers: { "Content-Type": "application/json" }, body });
      assert.equal((await answerOf(`${base}/items/%zz`)).status, 400);
      assert.equal((await post("{")).status, 400);
      assert.equal((await post(JSON.stringify("x".repeat(2000)))).status, 413);
    }));
});
