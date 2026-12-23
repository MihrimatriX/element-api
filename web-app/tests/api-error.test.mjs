import assert from "node:assert/strict";
import { describe, it } from "node:test";
import { apiError } from "../src/lib/apiError.ts";
import { ApiHttpError } from "../src/lib/http.ts";

const FALLBACK = "Satış yapılamadı.";
const told = (status, data) => apiError(new ApiHttpError(status, data), FALLBACK);

describe("the sentence a failed request shows", () => {
  it("is Turkish and says to come back when a service is away, whatever the server wrote", () => {
    const problem = {
      detail: "The price cannot be asked right now. Try again in a few seconds.",
      error: "The price cannot be asked right now. Try again in a few seconds.",
    };
    const away = "Sistem şu an yanıt veremiyor. Birkaç saniye sonra yeniden dene.";
    for (const status of [502, 503, 504]) assert.equal(told(status, problem), away);
    assert.equal(told(502, "<html>Bad Gateway</html>"), away);
  });

  it("keeps the sentence identity-service writes for people in `message`", () => {
    const message = "E-postasız beta: e-posta ile şifre kurtarma henüz yapılandırılmadı.";
    assert.equal(told(503, { detail: message, message }), message);
  });

  it("is one sentence when the session is over, not the gateway's words for developers", () => {
    const problem = { title: "Unauthorized", detail: "Sign in first. This address works with a session, not with an API key." };
    assert.equal(told(401, problem), "Oturumun kapanmış. Yeniden giriş yap.");
  });

  it("is the server's own when the request was refused", () => {
    assert.equal(told(400, { detail: "Insufficient holdings.", error: "Insufficient holdings." }), "Insufficient holdings.");
    assert.equal(told(409, "Order already shipped."), "Order already shipped.");
    assert.equal(told(400, { errors: { DuplicateEmail: ["Email is taken."], DuplicateUserName: ["Name is taken."] } }),
      "Bu e-posta zaten kayıtlı.");
  });

  it("is the caller's when nobody explained the failure", () => {
    assert.equal(told(500, null), FALLBACK);
    assert.equal(told(400, { status: 400 }), FALLBACK);
    assert.equal(apiError(new TypeError("Failed to fetch"), FALLBACK), FALLBACK);
  });
});
