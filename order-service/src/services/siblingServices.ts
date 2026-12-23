import type { Market, Quote, Wallets } from "../application/ports.js";
import { Grams, Kredi } from "../domain/amounts.js";
import { Decimal } from "../domain/decimal.js";
import type { CompoundSlug, CustomerId, ElementSymbol } from "../domain/ids.js";
import type { Compound } from "../domain/product.js";

/** Upper bound for every call to a sibling service, so a slow dependency cannot hang a request. */
const UPSTREAM_TIMEOUT_MS = 5000;

type Json = Readonly<Record<string, unknown>>;

/**
 * GETs a JSON document from a sibling service. Null means that the service does not have it (404). A network
 * error, a timeout, any other status and a body that is not JSON say nothing about it: "unavailable".
 */
async function fetchJson(url: string, headers?: Record<string, string>): Promise<Json | null | "unavailable"> {
  try {
    const response = await fetch(url, {
      headers,
      signal: AbortSignal.timeout(UPSTREAM_TIMEOUT_MS),
    });
    if (response.status === 404) return null;
    return response.ok ? ((await response.json()) as Json | null) : "unavailable";
  } catch {
    return "unavailable";
  }
}

/** A field in camelCase or PascalCase, read as an exact amount; null when it is missing or not a non-negative number. */
function decimalOf(json: Json | null, name: string): Decimal | null {
  return Decimal.parse(fieldOf(json, name));
}

function fieldOf(json: Json | null, name: string): unknown {
  return json?.[name] ?? json?.[name[0].toUpperCase() + name.slice(1)];
}

export interface MarketUrls {
  readonly catalog: string;
  readonly inventory: string;
  readonly compound: string;
}

/** Prices from catalog-service, grams from inventory-service, products from compound-service. */
export class HttpMarket implements Market {
  constructor(private readonly urls: MarketUrls) {}

  /**
   * "no-price" when catalog does not know the symbol or has no positive last price for it, so an order is
   * refused instead of priced from stale data. Without an ask price nothing is for sale, whatever the stock.
   */
  async quote(symbol: ElementSymbol): Promise<Quote | "no-price" | "unavailable"> {
    const [ticker, stock] = await Promise.all([
      fetchJson(`${this.urls.catalog}/api/v1/elements/${symbol}/ticker`),
      fetchJson(`${this.urls.inventory}/api/v1/stock/${symbol}`),
    ]);
    if (ticker === "unavailable") return ticker;
    const last = decimalOf(ticker, "last");
    if (!last?.isPositive) return "no-price";
    const ask = decimalOf(ticker, "ask");
    if (!ask?.isPositive) return { ask: last, last, available: Grams.ZERO };

    if (stock === "unavailable") return stock;
    const available = decimalOf(stock, "availableGrams");
    return { ask, last, available: available ? Grams.of(available) : Grams.ZERO };
  }

  /** "unknown" when compound-service does not have the slug, or gives it no positive price multiplier. */
  async compound(slug: CompoundSlug): Promise<Compound | "unknown" | "unavailable"> {
    const json = await fetchJson(`${this.urls.compound}/api/v1/compounds/${slug}`);
    if (json === "unavailable") return json;
    const priceMult = decimalOf(json, "priceMult");
    if (!priceMult?.isPositive) return "unknown";
    return {
      slug: String(fieldOf(json, "slug") ?? slug),
      formula: String(fieldOf(json, "formula") ?? slug),
      parentSymbol: String(fieldOf(json, "elementSymbol") ?? ""),
      priceMult,
    };
  }
}

/** The customer's balance from wallet-service (legacy wire field `balanceElx`; the value is KREDI). */
export class HttpWallets implements Wallets {
  constructor(
    private readonly url: string,
    private readonly internalApiKey: string,
  ) {}

  async balanceOf(customerId: CustomerId): Promise<Kredi | null> {
    const wallet = await fetchJson(`${this.url}/api/v1/me/wallet`, {
      INTERNAL_API_KEY: this.internalApiKey,
      "X-User-Id": customerId,
    });
    const balance = wallet === "unavailable" ? null : decimalOf(wallet, "balanceElx");
    return balance && Kredi.of(balance);
  }
}
