import { ApiHttpError } from "./http.ts";

/**
 * Turkish sentences for the ASP.NET Identity error codes registration can hit.
 * The user name is the e-mail, so a taken address reports both duplicate codes.
 * identity-service asks only for a length (Program.cs), so no PasswordRequires* code occurs.
 */
const IDENTITY_ERRORS: Record<string, string> = {
  DuplicateEmail: "Bu e-posta zaten kayıtlı.",
  DuplicateUserName: "Bu e-posta zaten kayıtlı.",
  InvalidEmail: "Geçerli bir e-posta adresi gir.",
  InvalidUserName: "Bu e-posta adresi kullanılamıyor.",
  PasswordTooShort: "Şifre en az 10 karakter olmalı.",
};

const AWAY_TEXT = "Sistem şu an yanıt veremiyor. Birkaç saniye sonra yeniden dene.";

/** What these mean does not depend on the request; the servers word it in English and for developers. */
const BY_STATUS: Record<number, string> = {
  401: "Oturumun kapanmış. Yeniden giriş yap.",
  502: AWAY_TEXT,
  503: AWAY_TEXT,
  504: AWAY_TEXT,
};

/**
 * Picks a user-facing message from a gateway error body, else returns `fallback`.
 * A session that is over and a service that is away get one Turkish sentence, unless the body
 * has a `message`: only identity-service sends that, and writes it in Turkish for people.
 * Reads `error`, `message` or `detail`, then message lists keyed by field or
 * error code: the `errors` member of a validation problem (sign-up reports
 * Identity's codes there), or the bare `{"DuplicateEmail": ["…"]}` body an
 * identity build from before that change sent. Known Identity codes become
 * Turkish sentences; other lists pass the server's text through.
 */
export function apiError(error: unknown, fallback: string): string {
  if (!(error instanceof ApiHttpError)) return fallback;
  const data = error.data;
  const known = BY_STATUS[error.status];
  if (known) {
    const message = (data as { message?: unknown } | null)?.message;
    return typeof message === "string" ? message : known;
  }
  if (typeof data === "string") return data;
  if (!data || typeof data !== "object") return fallback;
  const body = data as Record<string, unknown>;
  for (const key of ["error", "message", "detail"]) {
    const text = body[key];
    if (typeof text === "string") return text;
  }
  const lists = body.errors && typeof body.errors === "object" ? body.errors : body;
  const messages = Object.entries(lists).flatMap(([code, list]) =>
    Array.isArray(list) ? (IDENTITY_ERRORS[code] ?? list.map(String)) : [],
  );
  return [...new Set(messages)].join(" ") || fallback;
}
