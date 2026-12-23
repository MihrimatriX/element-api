import assert from "node:assert/strict";
import { once } from "node:events";
import type { Express } from "express";

/** Serves an app on a free port for as long as `use` runs. */
export async function withServer(app: Express, use: (baseUrl: string) => Promise<void>): Promise<void> {
  const server = app.listen(0, "127.0.0.1");
  await once(server, "listening");
  try {
    const address = server.address();
    assert(address && typeof address === "object");
    await use(`http://127.0.0.1:${address.port}`);
  } finally {
    server.close();
  }
}
