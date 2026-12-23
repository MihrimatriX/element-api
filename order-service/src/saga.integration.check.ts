// deploy/scripts/test-saga.ps1 runs this file against the local PostgreSQL in DATABASE_URL. The checks
// themselves are ordinary tests that `npm test` also runs, there on a throwaway container.
if (!process.env.DATABASE_URL) {
  throw new Error("Set DATABASE_URL to the local PostgreSQL test connection.");
}
await import("./saga.integration.test.js");
