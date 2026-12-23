/**
 * What both halves of the scientific refresh need: cached, polite downloads and the small conversions
 * between a source's text and a snapshot value. Used by refresh-scientific-catalog.mjs and pubchem-compounds.mjs.
 */
import { readFile, writeFile, mkdir, stat } from 'node:fs/promises';
import { pathToFileURL } from 'node:url';

export const root = new URL('../../', import.meta.url);
/** SCIENCE_CACHE points at another folder; a complete cache makes a refresh run without the network. */
const cache = process.env.SCIENCE_CACHE ? pathToFileURL(process.env.SCIENCE_CACHE + '/') : new URL('artifacts/science-cache/', root);

/** The licence of every source, the sources whose statements stay out of the records, and those of them whose GHS codes do not. */
const licenses = JSON.parse(await readFile(new URL('deploy/data/source-licenses.json', root), 'utf8'));

/** False for a source on the not_quoted list: its statements are left out, links to it and single facts are not. */
export const mayQuote = name => !licenses.not_quoted.includes(name);
/** The GHS codes of a source on the ghs_codes_from list are taken although its statements are not. */
export const mayTakeGhsCodes = name => mayQuote(name) || licenses.ghs_codes_from.includes(name);
/** True when the licence of a source excludes commercial use. */
export const nonCommercial = name => credit(name).commercial_use === 'no';

/** A name may go on after the one in the file ("NIST — isotope compositions"). A source without a known licence stops the refresh. */
function licenceOf(name) {
  const known = Object.keys(licenses.sources).find(key => name.startsWith(key));
  if (!known) throw new Error(`${name}: find out its licence and add it to deploy/data/source-licenses.json.`);
  return licenses.sources[known];
}
/** The credit a record carries for a source it quotes. */
export function credit(name) {
  const { license, license_url, commercial_use } = licenceOf(name);
  return { name, license, license_url, commercial_use };
}
/** A provenance source with its licence. */
export function licensed({ id, name, url, retrieved_at, fields }) {
  const { license, license_url } = licenceOf(name);
  return { id, name, url, license, license_url, retrieved_at, fields };
}

export const USER_AGENT = 'science-catalog-refresh/1.0';
const ATTEMPTS = 5;
/** PubChem asks for at most five requests a second; one request at a time with this pause stays below that. */
const PAUSE_MS = 250;

export const retrieved = new Date().toISOString().slice(0, 10);
/** Source URL -> date the cached copy was acquired (cache file mtime, or today when freshly downloaded). */
const acquisitionDates = new Map();
const pause = ms => new Promise(resolve => setTimeout(resolve, ms));

/**
 * Returns the body of `url` (parsed JSON by default), reusing <cache>/<name> unless --force is given or `fresh` is set.
 * A failed request is retried with growing pauses (Retry-After when the server sends one): PubChem answers 503 when it is busy.
 */
export async function download(url, name, { json = true, fresh = process.argv.includes('--force') } = {}) {
  const path = new URL(name, cache);
  if (!fresh) {
    try {
      const text = await readFile(path, 'utf8');
      acquisitionDates.set(url, (await stat(path)).mtime.toISOString().slice(0, 10));
      return json ? JSON.parse(text) : text;
    } catch {
      /* not cached yet: fetch it */
    }
  }
  for (let attempt = 1; ; attempt++) {
    let retryAfter = 0;
    try {
      const response = await fetch(url, { headers: { 'User-Agent': USER_AGENT }, signal: AbortSignal.timeout(60000) });
      if (!response.ok) {
        retryAfter = Number(response.headers.get('retry-after')) || 0;
        throw new Error(`${response.status} ${url}`);
      }
      const text = await response.text();
      const result = json ? JSON.parse(text) : text;
      await mkdir(cache, { recursive: true });
      await writeFile(path, text);
      acquisitionDates.set(url, retrieved);
      await pause(PAUSE_MS);
      return result;
    } catch (error) {
      if (attempt === ATTEMPTS) throw error;
      await pause(Math.max(retryAfter * 1000, 1000 * 2 ** attempt));
    }
  }
}

/** A finite number, or null for missing/blank/non-numeric input. */
export const number = value => value != null && String(value).trim() !== '' && Number.isFinite(Number(value)) ? Number(value) : null;

/**
 * Builds a provenance source entry. retrieved_at is the acquisition date of the URL that was
 * actually downloaded, which differs from the human-facing `url` for some sources.
 */
export const source = (id, name, url, fields) => {
  const acquisitionUrl = url.includes('periodic-table/') && id === 'pubchem' ? 'https://pubchem.ncbi.nlm.nih.gov/rest/pug/periodictable/JSON'
    : id === 'nist' ? 'https://physics.nist.gov/cgi-bin/Compositions/stand_alone.pl?ele=&all=all&ascii=ascii2'
    : id === 'pubchem' ? url.replace('/compound/', '/rest/pug_view/data/compound/') + '/JSON'
    : id === 'uniprot' ? `https://rest.uniprot.org/uniprotkb/${url.split('/')[4]}.json` : url;
  return licensed({ id, name, url, retrieved_at: acquisitionDates.get(acquisitionUrl) ?? retrieved, fields });
};
