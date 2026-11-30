import { API_BASE_URL } from "../config";
import { ApiHttpError, fetchJson, type JsonResponse } from "../lib/http";
import { readJson, writeJson } from "../lib/storage";
import type { ElementItem } from "./elementData";
import type { SessionAnswer } from "./session";
import { sessionFetch, startSession } from "./webSession";

/**
 * Client for the account and commerce gateway (`/api/v1`). A signed-in user's requests carry
 * the session cookies that identity-service set at sign-in (ADR 0009); no credential is kept
 * in browser storage. `webSession.ts` renews the session when its access token runs out.
 */

const DEFAULT_TIMEOUT_MS = 10_000;
const CATALOG_TIMEOUT_MS = 8_000;
const PAGE_SIZE = 100;

/**
 * Description of the API key earlier versions of the web app minted for themselves. The app
 * no longer uses one; the account page marks leftover keys so the user can revoke them.
 */
export const DASHBOARD_KEY_DESCRIPTION = "Web Dashboard Key";

// ---------------------------------------------------------------------------
// Requests
// ---------------------------------------------------------------------------

interface RequestOptions {
  body?: unknown;
  params?: Record<string, unknown>;
  headers?: Record<string, string>;
  timeout?: number;
  /**
   * Sign-in and registration: sent without renewing a session first, since there is none
   * yet (or an old one is being replaced). The cookies the answer sets are still stored.
   */
  anonymous?: boolean;
}

/** Builds `?a=1&b=2`, skipping `null`, `undefined` and empty-string values. */
function toQuery(params?: Record<string, unknown>): string {
  if (!params) return "";
  const query = new URLSearchParams();
  for (const [key, value] of Object.entries(params)) {
    if (value == null || value === "") continue;
    query.set(key, String(value));
  }
  const text = query.toString();
  return text ? `?${text}` : "";
}

/**
 * One gateway call. Resolves with the body; any other status than 2xx throws `ApiHttpError`.
 * A 401 that reaches here means the session is over (`webSession` already tried to renew it).
 */
async function request<T>(
  method: string,
  path: string,
  options: RequestOptions = {},
): Promise<T> {
  const url = `${API_BASE_URL}${path}${toQuery(options.params)}`;
  const sent = {
    method,
    headers: options.headers,
    body: options.body,
    timeoutMs: options.timeout ?? DEFAULT_TIMEOUT_MS,
  };
  const response: JsonResponse = options.anonymous
    ? await fetchJson(url, { ...sent, credentials: "include" })
    : await sessionFetch(url, sent);
  // ASP.NET answers `BadRequest("…")` in plain text; apiError shows that text as it is.
  const data = response.data ?? (response.text || null);
  if (!response.ok) throw new ApiHttpError(response.status, data);
  return data as T;
}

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

/**
 * Picks a user-facing message from a gateway error body, else returns `fallback`.
 * Reads `error`, `message` or `detail`, then message lists keyed by field or
 * error code: the `errors` member of a validation problem (sign-up reports
 * Identity's codes there), or the bare `{"DuplicateEmail": ["…"]}` body an
 * identity build from before that change sent. Known Identity codes become
 * Turkish sentences; other lists pass the server's text through.
 */
export function apiError(error: unknown, fallback: string): string {
  if (!(error instanceof ApiHttpError)) return fallback;
  const data = error.data;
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

// ---------------------------------------------------------------------------
// Auth and API keys
// ---------------------------------------------------------------------------

/** What sign-in answers. `token` is the same short-lived access token as the cookie, for scripts. */
interface LoginAnswer extends SessionAnswer {
  token?: string;
  email?: string;
  fullName?: string;
}

/** Sign-in and registration. Signing out is `signOut` in services/webSession. */
export const authService = {
  /**
   * Signs in. The session lives in the httpOnly cookies of the answer; this browser only
   * notes who signed in and until when. The token in the body is not kept.
   */
  login: async (credentials: {
    email: string;
    password: string;
    captchaToken?: string;
  }) => {
    const data = await request<LoginAnswer>("POST", "/auth/login", {
      body: credentials,
      anonymous: true,
    });
    if (!data.userId || !data.expiresInSeconds || !data.sessionExpiresAt)
      throw new Error("Giriş yanıtı beklenen biçimde değil.");
    startSession({
      userId: data.userId,
      expiresInSeconds: data.expiresInSeconds,
      sessionExpiresAt: data.sessionExpiresAt,
    });
    return data;
  },
  register: async (userData: {
    firstName: string;
    lastName: string;
    email: string;
    password: string;
    captchaToken?: string;
  }) => request("POST", "/auth/register", { body: userData, anonymous: true }),
};

/** An API key as listed for its owner; the secret itself is only shown once at creation. */
export interface ApiKeyRow {
  id: string;
  description: string;
  maskedKey: string;
  isActive: boolean;
  rateLimitTps: number;
}

/** API key management for the signed-in user. */
export const apiKeyService = {
  generate: async (description: string, rateLimitTps: number = 5) =>
    request<{ apiKey: string }>("POST", "/api-keys/generate", {
      body: { description, rateLimitTps },
    }),
  list: async () => request<ApiKeyRow[]>("GET", "/api-keys"),
  revoke: async (id: string) => {
    await request("DELETE", `/api-keys/${id}`);
  },
};

// ---------------------------------------------------------------------------
// Catalogue and market
// ---------------------------------------------------------------------------

/** Page numbers 2..total, for fetching the remaining pages in parallel. */
function pagesAfterFirst(total: number): number[] {
  return Array.from({ length: Math.max(0, total - 1) }, (_, i) => i + 2);
}

/** Live quote for one element. */
export interface Ticker {
  symbol: string;
  last: number;
  bid: number;
  ask: number;
  spreadPct: number;
  change24hPct: number | null;
  high24h: number;
  low24h: number;
  volume24hGrams: number;
  sparkline: { t: string; price: number }[];
  availableStock: number;
  currency: string;
}

/** One row of the market board or movers list. */
export interface BoardRow {
  availableStock?: number;
  symbol: string;
  last: number;
  change24hPct: number | null;
  bid: number;
  ask: number;
}

/** A sellable product: an element in elemental form or as a compound. */
export interface CompoundSku {
  properties?: {
    molecularFormula: string;
    molecularWeight: number;
    molecularWeightUnit: string;
    iupacName: string;
    inchiKey: string;
    pubChemId: number;
    sourceUrl: string;
    retrievedAt: string;
  } | null;
  id?: string;
  elementSymbol: string;
  slug: string;
  formula: string;
  name: string;
  nameTr: string;
  kind: string;
  gramsPerUnit: number;
  priceMult: number;
  summary: string;
  imageUrl?: string | null;
  imageHint?: string | null;
}

/** A page of compound SKUs. */
export interface CompoundList {
  info: {
    count: number;
    pages: number;
    next: string | null;
    prev: string | null;
  };
  results: CompoundSku[];
}

/** Older gateways answer with a bare array; newer ones with a (possibly partial) page envelope. */
function toCompoundList(
  data: Partial<CompoundList> | CompoundSku[],
): CompoundList {
  const singlePage = (count: number) => ({
    count,
    pages: 1,
    next: null,
    prev: null,
  });
  if (Array.isArray(data)) return { info: singlePage(data.length), results: data };
  const results = data.results ?? [];
  return {
    info: data.info ?? singlePage(data.results?.length ?? 0),
    results,
  };
}

/** Compound SKUs from the commerce catalogue. */
export const compoundService = {
  /** Every SKU, optionally for one element, fetching all pages. */
  all: async (params?: { element?: string }) => {
    const first = await compoundService.list({ ...params, pageSize: PAGE_SIZE });
    const later = await Promise.all(
      pagesAfterFirst(first.info.pages).map((page) =>
        compoundService.list({ ...params, page, pageSize: PAGE_SIZE }),
      ),
    );
    return [first, ...later].flatMap((list) => list.results);
  },
  list: async (params?: {
    element?: string;
    kind?: string;
    q?: string;
    page?: number;
    pageSize?: number;
  }) =>
    toCompoundList(
      await request<Partial<CompoundList> | CompoundSku[]>(
        "GET",
        "/compounds",
        { params, timeout: CATALOG_TIMEOUT_MS },
      ),
    ),
  get: async (slug: string) =>
    request<CompoundSku>("GET", `/compounds/${encodeURIComponent(slug)}`, {
      timeout: CATALOG_TIMEOUT_MS,
    }),
};

type ElementPage = { results: ElementItem[]; info: { pages: number } };

/** Commerce element catalogue and market data. */
export const elementService = {
  getElements: async (page = 1, pageSize = PAGE_SIZE) =>
    request<ElementPage>("GET", "/elements", { params: { page, pageSize } }),
  /** All 118 elements (two pages of 100). */
  getAllElements: async () => {
    const first: ElementPage | ElementItem[] =
      await elementService.getElements(1, PAGE_SIZE);
    // Older gateways answer with a bare array instead of a page envelope.
    if (Array.isArray(first)) return [...first];
    const later = await Promise.all(
      pagesAfterFirst(first.info?.pages ?? 1).map((page) =>
        elementService.getElements(page, PAGE_SIZE),
      ),
    );
    return [first, ...later].flatMap((elementPage) => elementPage.results || []);
  },
  getTicker: async (symbol: string) =>
    request<Ticker>("GET", `/elements/${symbol.toLowerCase()}/ticker`),
  getMovers: async (limit = 12) =>
    request<BoardRow[]>("GET", "/market/movers", { params: { limit } }),
  getBoard: async () => request<BoardRow[]>("GET", "/market/board"),
};

// ---------------------------------------------------------------------------
// Wallet and webhooks
// ---------------------------------------------------------------------------

/** Grams of one product the user owns, with the average purchase price. */
export interface Holding {
  symbol: string;
  grams: number;
  avgCostElx: number;
  compoundSlug: string;
  productLabel: string;
}

/**
 * One KREDI movement of the wallet. `deltaElx` is signed (a purchase is negative), so the
 * lines of a wallet add up to its balance. Members a kind does not have are `null`: the
 * welcome grant has no product, only a purchase or its refund names an order, and only a
 * desk sale records which compound it was.
 */
export interface LedgerEntry {
  id: string;
  /** "grant", "buy", "refund" or "sell"; kept open so a kind added later does not break the page. */
  kind: string;
  deltaElx: number;
  symbol: string | null;
  grams: number | null;
  orderId: string | null;
  compoundSlug: string | null;
  createdAt: string;
}

/** A page of the ledger, newest first; `nextCursor` asks for the page after it and is `null` on the last one. */
export interface LedgerPage {
  entries: LedgerEntry[];
  nextCursor: string | null;
  currency: string;
}

/** The signed-in user's KREDI wallet, its movements and holdings. */
export const walletService = {
  get: async () =>
    request<{ balanceElx: number; currency: string }>("GET", "/me/wallet"),
  holdings: async () => request<Holding[]>("GET", "/me/holdings"),
  /** One page of KREDI movements, newest first; pass the previous page's `nextCursor` for older ones. */
  ledger: async (cursor?: string | null, limit = 20) =>
    request<LedgerPage>("GET", "/me/ledger", { params: { limit, cursor } }),
  /** Sells to the desk; `saleKey` is sent as `Idempotency-Key` so a retried request does not sell twice. */
  sell: async (symbol: string, grams: number, compoundSlug?: string, saleKey?: string) =>
    request<{ proceedsElx: number }>("POST", "/desk/sell", {
      body: { symbol, grams, compoundSlug },
      headers: saleKey ? { "Idempotency-Key": saleKey } : undefined,
    }),
};

/** A registered webhook endpoint. */
export interface WebhookRow {
  id: string;
  url: string;
  events: string[];
}

/** Webhook registrations for the signed-in user. */
export const webhookService = {
  list: async () => request<WebhookRow[]>("GET", "/webhooks"),
  create: async (url: string, events: string[], secret: string) =>
    request("POST", "/webhooks", { body: { url, events, secret } }),
  remove: async (id: string) => {
    await request("DELETE", `/webhooks/${id}`);
  },
};

// ---------------------------------------------------------------------------
// Cart (browser-local)
// ---------------------------------------------------------------------------

/** localStorage key of the shop cart. */
const CART_KEY = "elementapi:elementalCart";
/** Product slug of the pure element (no compound), in the cart and in wallet holdings. */
export const ELEMENTAL_SLUG = "elemental";

/** One cart line. `requestId` doubles as the order's idempotency key. */
export interface CartItem {
  requestId?: string;
  symbol: string;
  slug: string;
  qty: number;
  formula: string;
  label: string;
  priceMult: number;
}

/** Identity of a cart line: element symbol plus product slug ("elemental" for the pure element). */
export function cartLineKey(symbol: string, slug?: string) {
  return `${symbol.toUpperCase()}:${(slug || ELEMENTAL_SLUG).toLowerCase()}`;
}

/** Repairs a stored line (missing fields get defaults); drops lines without a symbol or a positive quantity. */
function normalizeCartItem(raw: unknown): CartItem | null {
  const row = raw as Partial<CartItem> | null;
  if (
    !row ||
    typeof row.symbol !== "string" ||
    typeof row.qty !== "number" ||
    !Number.isFinite(row.qty) ||
    row.qty <= 0
  )
    return null;
  const slug = (row.slug || ELEMENTAL_SLUG).toLowerCase();
  const formula = row.formula || row.symbol;
  return {
    requestId: row.requestId || crypto.randomUUID(),
    symbol: row.symbol,
    slug,
    qty: row.qty,
    formula,
    label: row.label || (slug === ELEMENTAL_SLUG ? row.symbol : formula),
    priceMult: row.priceMult && row.priceMult > 0 ? row.priceMult : 1,
  };
}

/** Reads the stored cart; corrupt data reads as an empty cart. */
export function readCart(): CartItem[] {
  const stored = readJson<unknown>(CART_KEY, []);
  if (!Array.isArray(stored)) return [];
  return stored
    .map((row) => normalizeCartItem(row))
    .filter((row): row is CartItem => row != null);
}

/** Stores the cart. Without storage the cart simply lives for this page only. */
export function writeCart(items: CartItem[]) {
  writeJson(CART_KEY, items);
}

// ---------------------------------------------------------------------------
// Orders
// ---------------------------------------------------------------------------

/** An order as listed for its owner. */
export interface OrderRow {
  id: string;
  elementSymbol: string;
  quantity: number;
  totalPrice: number;
  status: string;
  trackingNumber?: string | null;
  productLabel?: string | null;
  compoundFormula?: string | null;
}

/** Order placement and history. */
export const orderService = {
  /** Places an order; `requestId` is sent as `Idempotency-Key` so a retried submit is not charged twice. */
  submitOrder: async (
    elementSymbol: string,
    quantity: number,
    compoundSlug?: string,
    requestId?: string,
  ) => {
    const body: {
      elementSymbol: string;
      quantity: number;
      compoundSlug?: string;
    } = { elementSymbol, quantity };
    if (compoundSlug && compoundSlug !== ELEMENTAL_SLUG)
      body.compoundSlug = compoundSlug;
    return request<OrderRow>("POST", "/orders", {
      body,
      headers: requestId ? { "Idempotency-Key": requestId } : undefined,
    });
  },
  list: async () => request<OrderRow[]>("GET", "/orders"),
  /**
   * Cancels an order that has not left for shipment yet and resolves with the stopped order;
   * asking again for an already cancelled order gives the same answer. Rejects with a 409
   * (`isOrderNotCancellable` in the commerce model) once the order is on its way or delivered.
   */
  cancel: async (orderId: string) =>
    request<OrderRow>("POST", `/orders/${encodeURIComponent(orderId)}/cancel`),
};

/** Turkish labels for the order saga states. */
export const orderStatusLabel: Record<string, string> = {
  Submitted: "Hazırlanıyor",
  StockReserved: "Ödeme",
  Shipping: "Kargoda",
  Completed: "Teslim",
  Failed: "İptal",
  Compensated: "İptal",
};
