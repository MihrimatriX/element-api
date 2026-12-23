import {
  Router,
  type ErrorRequestHandler,
  type RequestHandler,
  type Response,
} from "express";

const ROUTE_METHODS = ["get", "post", "delete", "put", "patch"] as const;

const PROBLEM_TITLES: Record<number, string> = {
  400: "Bad Request",
  401: "Unauthorized",
  402: "Payment Required",
  404: "Not Found",
  409: "Conflict",
  413: "Payload Too Large",
  503: "Service Unavailable",
};

/** Every 503 of the platform says when to come back. */
export const RETRY_AFTER_SECONDS = "5";

/** Wraps a handler so a thrown error or rejected promise reaches the error middleware. */
function forwardErrors(handler: RequestHandler): RequestHandler {
  return (req, res, next) => {
    Promise.resolve()
      .then(() => handler(req, res, next))
      .catch(next);
  };
}

/**
 * Creates an Express Router whose route handlers may be async.
 * Express 4 does not forward rejected async handlers to error middleware, so every handler is wrapped.
 */
export function asyncRouter(): Router {
  const router = Router();
  for (const method of ROUTE_METHODS) {
    const register = router[method].bind(router);
    const registerWrapped = (path: string, ...handlers: RequestHandler[]) =>
      register(path, ...handlers.map(forwardErrors));
    router[method] = registerWrapped as (typeof router)[typeof method];
  }
  return router;
}

/**
 * Sends an RFC 7807 style application/problem+json error.
 * The duplicate `error` field keeps older clients that only read `error` working. A 503 says when to come back.
 */
export function problem(
  res: Response,
  status: number,
  detail: string,
  extra?: Record<string, unknown>,
) {
  if (status === 503) res.set("Retry-After", RETRY_AFTER_SECONDS);
  return res
    .status(status)
    .type("application/problem+json")
    .json({
      type: `https://httpstatuses.com/${status}`,
      title: PROBLEM_TITLES[status] ?? "Error",
      status,
      detail,
      error: detail,
      ...extra,
    });
}

/** Nothing is wrong with the request: it works again when what it needs is back. The other services use these words. */
export function temporarilyUnavailable(res: Response) {
  return problem(res, 503, "The data cannot be read or changed right now. Try again in a few seconds.");
}

/**
 * Last-resort error middleware: maps client errors to their 4xx status and every other error to a generic 503,
 * so internal details (SQL, stack traces) never reach the client.
 */
export const httpErrorHandler: ErrorRequestHandler = (err, _req, res, next) => {
  if (res.headersSent) return next(err);
  if (err?.type === "entity.too.large") {
    return problem(res, 413, "Request body too large.");
  }
  if (err?.type === "entity.parse.failed") {
    return problem(res, 400, "Invalid JSON body.");
  }
  // Other client mistakes (bad URL escape, unsupported charset) carry their own 4xx status;
  // answering 503 would tell an honest client to retry a request that can never succeed.
  if (err?.status >= 400 && err?.status < 500) {
    return problem(res, err.status, "Bad request.");
  }
  // pino-http logs res.err (with stack) server-side; the client only sees the generic detail.
  res.err = err;
  temporarilyUnavailable(res);
};
