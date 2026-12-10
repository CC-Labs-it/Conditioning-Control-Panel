/* ============================================================================
 * dome/air/words.js - where the dome's subliminal words come from (lane B,
 * wave 2). The owner: "drawn from their CCP active set, if not from the basic
 * preset we got".
 *
 *   1. The phrases switched on in the app's own SubliminalPool (his active
 *      set), handed on by the kit server's one read-only route
 *      GET /__dome/subliminals.json -> { phrases: [...] } (no-store; 404 when
 *      the settings file or the key is missing). Only that one key's switched-on
 *      names ever leave the server.
 *   2. The app's default pool, BuiltInMods.CCPDefault.SubliminalPool in the C#
 *      source (Models/BuiltInMods.cs), carried here as data: the list a fresh
 *      install starts with.
 *   3. DtRH's own words (dtrh/engine/settings.js activeWords), passed in.
 *
 * Nothing here ever logs a phrase: stats name the source and the count only.
 * ==========================================================================*/

export const ROUTE = '/__dome/subliminals.json';

/** BuiltInMods.CCPDefault.SubliminalPool, every entry on (Models/BuiltInMods.cs, CreateCCPDefault). */
export const CCP_DEFAULT_POOL = Object.freeze(['FOCUS', 'BREATHE', 'RELAX', 'LISTEN', 'DEEPER', 'OBEY', 'SUBMIT', 'QUIET MIND', 'EMPTY', 'DROP', 'TRANCE']);

export const MAX_PHRASES = 400;
export const MAX_LEN = 48;

/** Strings only, trimmed, non-empty, at most MAX_LEN long, no repeats (case kept), at most MAX_PHRASES. */
export function cleanPhrases(list) {
  if (!Array.isArray(list)) return [];
  const out = [], seen = new Set();
  for (const p of list) {
    if (typeof p !== 'string') continue;
    const s = p.replace(/\s+/g, ' ').trim();
    if (!s || s.length > MAX_LEN || seen.has(s)) continue;
    seen.add(s);
    out.push(s);
    if (out.length >= MAX_PHRASES) break;
  }
  return out;
}

/** The first non-empty list of the three, with its source name. */
export function chooseWords(active, dtrh = []) {
  const a = cleanPhrases(active);
  if (a.length) return { words: a, source: 'ccp-active' };
  const d = cleanPhrases([...CCP_DEFAULT_POOL]);
  if (d.length) return { words: d, source: 'ccp-default' };
  const w = cleanPhrases(dtrh);
  if (w.length) return { words: w, source: 'dtrh' };
  return { words: [], source: 'none' };
}

/** Ask the kit server for the active set (null when it has none or cannot be reached). */
export async function fetchActive(fetchFn = (typeof fetch === 'function' ? fetch : null)) {
  if (!fetchFn) return null;
  try {
    const r = await fetchFn(ROUTE, { cache: 'no-store' });
    if (!r || !r.ok) return null;
    const j = await r.json();
    return j && Array.isArray(j.phrases) ? j.phrases : null;
  } catch (e) { return null; }
}
