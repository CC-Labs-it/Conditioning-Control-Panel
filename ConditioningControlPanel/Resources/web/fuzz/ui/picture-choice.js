/* ui/picture-choice.js - the pure half of the pictures choice beside the theme (ui/pictures.js keeps it, ui/niche-card.js
 * shows it, sim/save.js keeps it in the lifetime save). No DOM, no imports.
 *
 * THE PICTURES CHOICE (owner 2026-12-07): the theme keeps its words and its game, and beside it the player picks where the
 * pictures come from: the theme's own (the default), the theme's own plus up to PICTURE_PICKS of the host's niches, or
 * those niches instead. The host names its niches in init caps.scrolller.catalog ({id, label}, never a sub); a host that
 * names none gets no choice and the same asks as before. The choice is kept in the lifetime save (sim/save.js), so it
 * outlives a run and rides along with the save. */
export const PICTURE_PICKS = 3;
const NICHE_ID = /^[a-z0-9_-]{1,32}$/;
/** caps.scrolller.catalog, checked: ids and labels only, no repeats, 64 at most. */
export function readCatalog(raw) {
  const out = [];
  if (!Array.isArray(raw)) return out;
  for (const n of raw.slice(0, 64)) {
    const id = typeof n?.id === 'string' ? n.id : '', label = typeof n?.label === 'string' ? n.label.trim().slice(0, 32) : '';
    if (NICHE_ID.test(id) && label && !out.some((c) => c.id === id)) out.push({ id, label });
  }
  return out;
}
/** A saved or picked choice, checked: { keep, niches } with PICTURE_PICKS ids at most, or null for the theme's own.
 *  With a catalog, ids it does not name drop. No niche reads as the theme's own whatever keep says. */
export function cleanChoice(raw, catalog = null) {
  if (!raw || typeof raw !== 'object') return null;
  const niches = [];
  for (const id of Array.isArray(raw.niches) ? raw.niches : []) {
    if (typeof id !== 'string' || !NICHE_ID.test(id) || niches.includes(id)) continue;
    if (catalog && !catalog.some((c) => c.id === id)) continue;
    niches.push(id);
    if (niches.length === PICTURE_PICKS) break;
  }
  return niches.length ? { keep: raw.keep !== false, niches } : null;
}
