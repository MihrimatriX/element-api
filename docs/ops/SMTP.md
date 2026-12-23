# SMTP checklist (register / password reset)

Product decision: the e-postasız beta is allowed. Leave SMTP empty; recovery stays off.

| Variable | Purpose |
|----------|---------|
| `SMTP_HOST` / `SMTP_PORT` | Relay. Use port **587** (STARTTLS). Port 465 (TLS from the first byte) is not supported |
| `SMTP_USER` / `SMTP_PASSWORD` | Auth (if any) |
| `SMTP_FROM` | From address; its domain must be verified at the provider |
| `SMTP_ENABLE_SSL` | Keep `true`. The relay's certificate must be one the container trusts, or every mail is refused |

## Checklist

- [x] Decide: e-postasız beta (product decision; Resend later when keys exist)
- [x] Beta: all `SMTP_*` empty in `docker/.env.public.prod` fill; recovery stays off
- [ ] If switching to live: host reachable from identity container; From domain allowed by provider
- [ ] If switching to live: register one account, follow the mail, then use "forgot password" once
- [ ] Optional later: Resend API key (not wired as default; see LOCAL-VERIFICATION)

## What was tested

The whole flow was run against a real SMTP server that demands STARTTLS and a password (2026-12-23): verification mail,
password reset, a link that works only once, an untrusted certificate and a wrong password. When the relay refuses a mail,
`POST /api/v1/auth/email/send-verification` answers `503` and the next click may try again at once. "Forgot password" never tells the
caller, because its answer must not reveal which addresses have an account; the identity log has a warning, without the address.

Do not commit real SMTP passwords. Prefer provider API keys in gitignored env only.
