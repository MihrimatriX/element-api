import assert from "node:assert/strict";
import { execFileSync } from "node:child_process";
import { afterEach, describe, it } from "node:test";
import { fileURLToPath } from "node:url";
import { intFromEnv } from "./config.js";

describe("intFromEnv", () => {
  afterEach(() => {
    delete process.env.TEST_INT;
  });

  it("uses the fallback when the variable is unset or empty", () => {
    assert.equal(intFromEnv("TEST_INT", 7), 7);
    process.env.TEST_INT = "";
    assert.equal(intFromEnv("TEST_INT", 7), 7);
    process.env.TEST_INT = "0";
    assert.equal(intFromEnv("TEST_INT", 7), 0);
  });

  it("stops the start on a typo", () => {
    for (const typo of ["abc", "1.5", "-1", "5s"]) {
      process.env.TEST_INT = typo;
      assert.throws(() => intFromEnv("TEST_INT", 7), /TEST_INT must be a non-negative integer/);
    }
  });
});

describe("creditLimit", () => {
  // Read when the module loads, so each case is a process of its own.
  const limitWith = (value: string | undefined) => {
    const env: NodeJS.ProcessEnv = { ...process.env };
    delete env.CREDIT_LIMIT;
    if (value !== undefined) env.CREDIT_LIMIT = value;
    const config = new URL("./config.ts", import.meta.url).href;
    const script = `const { config } = await import("${config}"); console.log(config.creditLimit.toNumber());`;
    return execFileSync(process.execPath, ["--import", "tsx", "--input-type=module", "-e", script], { env, stdio: "pipe" })
      .toString()
      .trim();
  };

  it("is wallet-service's CREDIT_LIMIT, 50000 KREDI when it is unset or empty", () => {
    assert.equal(limitWith(undefined), "50000");
    assert.equal(limitWith(""), "50000");
    assert.equal(limitWith("250.5"), "250.5");
  });

  it("stops the start on a limit nobody could order under", () => {
    for (const typo of ["50.000,00", "-1", "0", "many"]) {
      assert.throws(() => limitWith(typo), /CREDIT_LIMIT must be a positive amount/);
    }
  });
});

describe("the internal API key in production", () => {
  // The rule runs when the module loads, so each case is a process of its own.
  const starts = (key: string | undefined, environment = "production") => {
    const env: NodeJS.ProcessEnv = { ...process.env, NODE_ENV: environment };
    delete env.INTERNAL_API_KEY;
    if (key !== undefined) env.INTERNAL_API_KEY = key;
    const config = fileURLToPath(new URL("./config.ts", import.meta.url));
    try {
      execFileSync(process.execPath, ["--import", "tsx", config], { env, stdio: "pipe" });
      return true;
    } catch (err) {
      assert.match(String((err as { stderr: Buffer }).stderr), /unique production INTERNAL_API_KEY/);
      return false;
    }
  };

  it("must be set, long and not an example value", () => {
    assert.equal(starts("0123456789abcdef0123456789abcdef"), true);
    assert.equal(starts(undefined), false);
    assert.equal(starts("0123456789abcdef"), false);
    assert.equal(starts("replace-with-a-long-random-secret-value"), false);
    assert.equal(starts(undefined, "development"), true);
  });
});
