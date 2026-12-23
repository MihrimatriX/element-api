import { useEffect, useState } from "react";
import compoundSnapshotUrl from "../../../science-service/Data/scientific-compounds.json?url";
import elementSnapshotUrl from "../../../science-service/Data/scientific-elements.json?url";
import { SCIENCE_BASE_URL } from "../config";

/**
 * Client for the public scientific API (`/api/v2`) with an offline fallback:
 * when a request fails, the record or list comes from the snapshot file the
 * API itself serves from, published next to the site.
 */

/** Any JSON value, as returned by the scientific API. */
export type JsonValue =
  | string
  | number
  | boolean
  | null
  | JsonValue[]
  | { [key: string]: JsonValue };

/** A full record viewed as plain JSON (used to render every section generically). */
export type ScientificRecord = { [key: string]: JsonValue };

/** A photo or structure drawing with its licence and attribution. */
export interface AtlasMedia {
  url: string;
  caption: string;
  source_url: string;
  creator: string | null;
  license: string;
  license_url: string | null;
  retrieved_at: string;
}

/** Editorial text, media and outbound links shared by element and compound records. */
export interface AtlasFields {
  editorial: {
    summary: string;
    uses: string[];
    story: string | null;
    sources: { name: string; url: string }[];
  };
  media: { photo: AtlasMedia | null; structure: AtlasMedia | null };
  external_links: {
    wikipedia: { url: string; language: string } | null;
    pubchem: string;
  };
}

/** The element fields the UI reads; the full record has many more (see `ScientificRecord`). */
export interface ScientificElement extends AtlasFields {
  id: string;
  symbol: string;
  atomic_number: number;
  names: { tr: string; en: string };
  classification: {
    category: string;
    period: number;
    group: number | null;
    block: string;
    series: string;
  };
  layout: { row: number; column: number };
  atomic_properties: {
    atomic_mass: number | null;
    electron_configuration: { short: string | null };
    electrons_per_shell: number[];
    electronegativity: { pauling: number | null };
  };
  thermodynamic_properties: {
    standard_state: string | null;
    melting_point: { k: number | null; c: number | null };
    boiling_point: { k: number | null; c: number | null };
    density_g_cm3: { reported: number | null };
  };
}

/** The compound fields the UI reads. */
export interface ScientificCompound extends AtlasFields {
  id: string;
  slug: string;
  names: { tr: string; en: string; iupac: string | null };
  identifiers: { pubchem_cid: number };
  molecular_properties: {
    molecular_formula: string;
    molecular_weight_g_mol: number;
  };
  display_formula: string;
  composition: { symbol: string; count: number }[];
}

type ScienceKind = "elements" | "compounds";

const REQUEST_TIMEOUT_MS = 15_000;
/** The API's largest page: 118 elements and 214 compounds each fit in one request. */
const LIST_QUERY = "pageSize=250&view=summary";

/** Absolute API URL for a path such as `elements/fe`. */
export const scienceUrl = (path: string) => `${SCIENCE_BASE_URL}/${path}`;

/** In-flight and settled responses by URL; a failed request is evicted so it can be retried. */
const responseCache = new Map<string, Promise<unknown>>();

const UNREACHABLE_MESSAGE = "Bilimsel veri servisine ulaşılamadı.";

/** The API answered 404: the record does not exist, which is not the same as the service being down. */
class ScienceNotFoundError extends Error {}

async function fetchJson(url: string): Promise<unknown> {
  // A network failure or timeout rejects with a browser message; the UI shows ours instead.
  const response = await fetch(url, {
    signal: AbortSignal.timeout(REQUEST_TIMEOUT_MS),
    credentials: "omit",
  }).catch(() => {
    throw new Error(UNREACHABLE_MESSAGE);
  });
  if (response.status === 404) throw new ScienceNotFoundError("Kayıt bulunamadı.");
  if (!response.ok) throw new Error(UNREACHABLE_MESSAGE);
  return response.json();
}

function getCached<T>(url: string): Promise<T> {
  let pending = responseCache.get(url);
  if (!pending) {
    pending = fetchJson(url).catch((error) => {
      responseCache.delete(url);
      throw error;
    });
    responseCache.set(url, pending);
  }
  return pending as Promise<T>;
}

/** One full record from the API, or every record of a kind in the summary view. */
async function requestScience<T>(kind: ScienceKind, id?: string): Promise<T> {
  if (id) return getCached<T>(scienceUrl(`${kind}/${encodeURIComponent(id)}`));
  return (await getCached<{ results: T }>(scienceUrl(`${kind}?${LIST_QUERY}`))).results;
}

/**
 * The snapshot's record or list; `undefined` when it has none or cannot be fetched. Each file is
 * about 1 MB and is requested only here, so a visitor with a working API never pays for it.
 * Fetched, not imported: a failed import reloads the page (main.tsx), and offline that leaves the app.
 */
async function localFallback<T>(kind: ScienceKind, id?: string): Promise<T | undefined> {
  const [url, idField] =
    kind === "elements" ? [elementSnapshotUrl, "symbol"] : [compoundSnapshotUrl, "slug"];
  const records = await getCached<ScientificRecord[]>(url).catch(() => undefined);
  const wanted = id?.toLowerCase();
  const found = wanted
    ? records?.find((record) => String(record[idField]).toLowerCase() === wanted)
    : records;
  return found as T | undefined;
}

interface RemoteResult<T> {
  key: string;
  data?: T;
  error?: string;
  notFound?: boolean;
}

/**
 * One record (`id` given) or the whole list of a kind. `data` stays undefined
 * while the API answers; a failed request falls back to the local snapshot.
 * `error` is set when there is nothing to show; `notFound` then tells a record
 * the API does not know (404, no fallback) from an unreachable service.
 */
export function useScience<T>(kind: ScienceKind, id?: string) {
  const key = `${kind}/${id ?? ""}`;
  const [remote, setRemote] = useState<RemoteResult<T> | null>(null);
  const [attempt, setAttempt] = useState(0);

  useEffect(() => {
    let active = true;
    requestScience<T>(kind, id)
      .then(
        (data): RemoteResult<T> => ({ key, data }),
        async (error: Error): Promise<RemoteResult<T>> => {
          if (error instanceof ScienceNotFoundError)
            return { key, error: error.message, notFound: true };
          const data = await localFallback<T>(kind, id);
          return { key, data, error: data ? undefined : error.message };
        },
      )
      .then((result) => {
        if (active) setRemote(result);
      });
    return () => {
      active = false;
    };
  }, [kind, id, key, attempt]);

  const current = remote?.key === key ? remote : null;
  return {
    data: current?.data,
    error: current?.error,
    notFound: current?.notFound ?? false,
    retry: () => {
      setRemote(null);
      setAttempt((count) => count + 1);
    },
  };
}

const scienceNumber = new Intl.NumberFormat("tr-TR", {
  maximumSignificantDigits: 7,
});

/** Formats a measured value in Turkish notation (7 significant digits), or "—" when unknown. */
export const formatScience = (value: number | null | undefined, unit = "") =>
  value == null
    ? "—"
    : `${scienceNumber.format(value)}${unit ? ` ${unit}` : ""}`;
