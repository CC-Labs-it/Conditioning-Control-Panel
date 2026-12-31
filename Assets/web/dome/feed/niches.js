/* ============================================================================
 * dome/feed/niches.js - which Scrolller niches the dome pulls (lane A, wave 4).
 * No DOM and no three.js: node tests import it bare.
 *
 * The owner: "throw in some more niches per preset". The list is ONE value, the
 * same shape the app's FypOnlineNiches and DtRH's media.niches carry: catalog
 * ids (FypOnlineCoordinator.Catalog), plus `own` for the niches the owner has
 * ticked in the app. A later preset sets it with media.setNiches(list), or the
 * page is opened with ?niches=a,b,c; the kit server's dome pool
 * (/__dome/pool.json) pulls from exactly those. The default is the owner's own
 * niches widened with the hypnotic ones the dome is made for.
 * ==========================================================================*/

/** The app's niche ids (FypOnlineCoordinator.Catalog, the same list serve-dtrh.mjs carries). */
export const NICHE_IDS = Object.freeze(['hypno', 'bimbo', 'sissy', 'hentai', 'censored', 'bbc', 'goon', 'amateur', 'relapse',
  'bambisleep', 'futa', 'cosplay', 'beta']);
/** The dome's own default: the owner's niches, then the trance-side ones. */
export const NICHES_DEFAULT = Object.freeze(['own', 'hypno', 'bambisleep', 'bimbo', 'sissy', 'goon']);
export const NICHES_MAX = 8;

/** A list of niche ids made clean: known ids and `own`, lower case, distinct, at most NICHES_MAX. Pure. */
export function cleanNiches(list) {
  const out = [];
  for (const raw of Array.isArray(list) ? list : String(list || '').split(',')) {
    const k = String(raw).trim().toLowerCase();
    if ((k === 'own' || NICHE_IDS.includes(k)) && !out.includes(k)) out.push(k);
    if (out.length >= NICHES_MAX) break;
  }
  return out;
}

/** ?niches=a,b,c, else the default. Pure. */
export function readNiches(search) {
  let raw = null;
  try { raw = new URLSearchParams(search || '').get('niches'); } catch (e) { raw = null; }
  const got = raw ? cleanNiches(raw) : [];
  return got.length ? got : NICHES_DEFAULT.slice();
}
