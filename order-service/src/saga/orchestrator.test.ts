import assert from "node:assert/strict";
import { describe, it } from "node:test";
import { parseEnvelope } from "../messaging/massTransit.js";
import { deletedUserIdOf } from "./orchestrator.js";

const USER = "0b7f3f0e-5b0a-4a57-9c1c-2d1c4a3e9f10";

/** A UserDeletedEvent as it arrives from the broker. */
const userDeleted = (message: unknown) =>
  parseEnvelope(
    Buffer.from(
      JSON.stringify({
        messageId: "7a1d6f1c-8f0e-4a39-b0a5-0d6a1c7f2e11",
        messageType: ["urn:message:Element.Shared.Events:UserDeletedEvent"],
        message,
      }),
    ),
  );

describe("reading an account deletion", () => {
  it("finds the account whichever casing the publisher uses", () => {
    // identity-service is .NET: MassTransit writes camelCase, a hand-made message may not.
    assert.equal(deletedUserIdOf(userDeleted({ userId: USER, deletedAt: "2026-11-30T10:00:00Z" })), USER);
    assert.equal(deletedUserIdOf(userDeleted({ UserId: USER })), USER);
  });

  it("returns the lowercase id customer_id is stored as", () => {
    assert.equal(deletedUserIdOf(userDeleted({ userId: USER.toUpperCase() })), USER);
  });

  it("has nothing to delete without a usable id", () => {
    assert.equal(deletedUserIdOf(userDeleted({ deletedAt: "2026-11-30T10:00:00Z" })), undefined);
    assert.equal(deletedUserIdOf(userDeleted({ userId: "not-an-id" })), undefined);
    assert.equal(deletedUserIdOf(userDeleted(null)), undefined);
  });
});
