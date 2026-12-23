import express, { type Express } from "express";
import helmet from "helmet";
import type { HealthReport } from "./health.js";
import { httpErrorHandler, problem } from "./http.js";
import { requestLogger } from "./observability.js";
import { registerOpsEndpoints } from "./ops.js";
import { apiInfoRouter } from "./routes/apiInfo.js";
import { createOrdersRouter, type OrderUseCases } from "./routes/orders.js";

/** What the HTTP API needs from the rest of the service. */
export interface AppDependencies extends OrderUseCases {
  readonly internalApiKey: string;
  readonly checkHealth: () => Promise<HealthReport>;
}

/** Builds the HTTP API; it does not listen yet. */
export function createApp(dependencies: AppDependencies): Express {
  const app = express();
  app.use(
    helmet({
      // Behind gateway/Caddy; API JSON only — no CSP needed here.
      contentSecurityPolicy: false,
      crossOriginEmbedderPolicy: false,
    }),
  );
  app.use(express.json({ limit: "32kb" }));
  app.use(requestLogger);
  registerOpsEndpoints(app, dependencies.checkHealth);
  app.use("/api/v1", apiInfoRouter);
  app.use("/api/v1/orders", createOrdersRouter(dependencies, dependencies.internalApiKey));
  // JSON 404 instead of Express's HTML "Cannot GET …" page (public API surface).
  app.use((_req, res) => problem(res, 404, "Not found."));
  app.use(httpErrorHandler);
  return app;
}
