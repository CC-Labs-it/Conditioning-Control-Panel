/* sim/stickers.js - the Sticker Book rules. Pure: no DOM, no clock, no rng.
 *
 * Two records, on purpose:
 *  - this run: the Achievements row's own store ('earned'), the ten-cell meter. A 'run' sticker can be earned
 *    again next run and fills the meter again.
 *  - the book: life.stickers (sticker id -> the run it was first earned in) and life.tally (lifetime counters).
 *    It never empties; Forget everything is the only way out.
 * The meter keeps the old rule (+10% per ten stickers this run) and its old ceiling: the 33 achievements could
 * never fill more than three meters, so the book's extra stickers never pay past +30%. */

import { LIFE_TALLIES, STICKER_BY_ID, STICKERS } from '../data/content/stickers.js';
import { THEME_IDS } from '../data/content/themes.js';
import { OFF_SHELF } from './economy.js';
import { isCut } from '../ui/edition.js';
import { HERD_ENDINGS } from '../data/fate.js';
import { SEASON_UPS_KEY } from './season.js';

export const METER_CELLS = 10;
export const METER_STEP = 0.1;
export const METER_MAX_STEPS = 3;

/** Earnings multiplier for this run's sticker count. */
export function meterMult(earnedThisRun) {
  return 1 + Math.min(METER_MAX_STEPS, Math.floor(earnedThisRun / METER_CELLS)) * METER_STEP;
}

/** The run number a sticker earned right now belongs to: runs counts finished runs. */
export const currentRun = (life) => (life?.runs || 0) + 1;

const split = (when) => { const i = when.lastIndexOf(':'); return [when.slice(0, i), when.slice(i + 1)]; };

/** Is a sticker's condition met? st = {taps, buys, total, clock, picks, owned, tally}; life = the lifetime save. */
export function met(sticker, st, life) {
  const [what, raw] = split(sticker.when);
  const need = Number(raw);
  const lt = life?.tally || {};
  if (what.startsWith('life.')) return (lt[what.slice(5)] || 0) >= need;
  switch (what) {
    case 'taps': return (st.taps || 0) >= need;
    case 'buys': return (st.buys || 0) >= need;
    case 'total': return (st.total || 0) >= need;
    case 'minutes': return (st.clock || 0) >= need * 60000;
    case 'forks': return Object.keys(st.picks || {}).length >= need;
    case 'theme': return st.picks?.f5 === raw;
    case 'owns': return !!st.owned?.[raw];
    case 'ending': return (life?.endings?.[raw] || 0) > 0;
    case 'endings': return Object.keys(life?.endings || {}).length >= need;
    /* The Panel (a herd ending) is a bonus: Every Ending never needs it. */
    case 'shelfEndings': return Object.keys(life?.endings || {}).filter((id) => !OFF_SHELF.has(id) && !HERD_ENDINGS.includes(id)).length >= need;
    case 'themes': return STICKERS.filter((s) => s.id.startsWith('t_') && s.when.startsWith('theme:') && life?.stickers?.[s.id]).length >= need;
    case 'depth': return (life?.prestige?.depth || 0) >= need;
    case 'core': return !!life?.prestige?.core;
    case 'llamas': return (life?.llamas || 0) >= need;
    default: return ((st.tally || {})[what] || 0) >= need;
  }
}

/** Run stickers whose condition is met and that this run has not earned yet, in book order. */
export function dueThisRun(st, life, earned) {
  return STICKERS.filter((s) => s.scope === 'run' && !earned.has(s.id) && met(s, st, life));
}

/** Writes a sticker into the book. Answers true when the book did not have it yet. */
export function earnSticker(life, id, run = currentRun(life)) {
  if (!life || !STICKER_BY_ID[id]) return false;
  life.stickers ||= {};
  if (life.stickers[id]) return false;
  life.stickers[id] = Math.max(1, Math.floor(run));
  if (SEASON_STICKERS.includes(id)) mirrorSeason(life);
  return true;
}

/** Adds to a lifetime counter the book reads (life.tally). */
export function noteLife(life, key, n = 1) {
  if (!life || !LIFE_TALLIES.includes(key)) return 0;
  life.tally ||= {};
  life.tally[key] = (life.tally[key] || 0) + n;
  if (SEASON_TALLIES.includes(key)) mirrorSeason(life);
  return life.tally[key];
}

/* ---- the Christmas stickers outlive an older game (review correction, 2026-12-17) ----
 * An older game's parser keeps only the sticker ids and counters it knows, so its first save drops the two Christmas
 * stickers and their two counters. Every parser keeps life.store as it is, so the two ids and the two counters are
 * mirrored into life.store.season_ups (`stickers`, `tally`) whenever they change, and merged back on load. The merge
 * runs all year: it restores a sticker only when the mirror holds its id, and it never lowers a count. */
export const SEASON_STICKERS = Object.freeze(['x_antler', 'x_snow']);
export const SEASON_TALLIES = Object.freeze(['antler', 'snow']);
const isBag = (o) => !!o && typeof o === 'object' && !Array.isArray(o);
const cleanCount = (v, hi) => (Number.isFinite(v) && v >= 1 ? Math.floor(Math.min(v, hi)) : 0);
/** Copies the two Christmas stickers and their counters into the mirror; keeps every other key there and never lowers a
 *  count it holds. Writes nothing for a player who has none of them. Answers true when the mirror changed. */
export function mirrorSeason(life) {
  if (!life) return false;
  const st = SEASON_STICKERS.filter((id) => cleanCount(life.stickers?.[id], 1e6));
  const ta = SEASON_TALLIES.filter((k) => cleanCount(life.tally?.[k], 1e9));
  if (!st.length && !ta.length) return false;
  life.store ||= {};
  const bag = isBag(life.store[SEASON_UPS_KEY]) ? life.store[SEASON_UPS_KEY] : (life.store[SEASON_UPS_KEY] = {});
  let changed = false;
  if (st.length) {
    const ms = isBag(bag.stickers) ? bag.stickers : (bag.stickers = {});
    for (const id of st) if (!cleanCount(ms[id], 1e6)) { ms[id] = cleanCount(life.stickers[id], 1e6); changed = true; }
  }
  if (ta.length) {
    const mt = isBag(bag.tally) ? bag.tally : (bag.tally = {});
    for (const k of ta) {
      const v = cleanCount(life.tally[k], 1e9);
      if (v > cleanCount(mt[k], 1e9)) { mt[k] = v; changed = true; }
    }
  }
  return changed;
}
/** On load: a Christmas sticker or a higher count found in the mirror and missing from the book is put back. A sticker
 *  comes back only when the mirror holds its id; a count is only ever raised. Then the mirror is brought up to date. */
export function restoreSeason(life) {
  if (!life) return;
  const bag = life.store?.[SEASON_UPS_KEY];
  if (isBag(bag)) {
    if (isBag(bag.stickers)) {
      for (const id of SEASON_STICKERS) {
        const n = cleanCount(bag.stickers[id], 1e6);
        if (n && STICKER_BY_ID[id] && !life.stickers?.[id]) (life.stickers ||= {})[id] = n;
      }
    }
    if (isBag(bag.tally)) {
      for (const k of SEASON_TALLIES) {
        const n = cleanCount(bag.tally[k], 1e9);
        if (n > (life.tally?.[k] || 0)) (life.tally ||= {})[k] = n;
      }
    }
  }
  mirrorSeason(life);
}

/** Writes every lifetime sticker the save already earns (endings, themes count, Renewal, llamas, life tallies).
 *  Answers the ids that are new in the book. run defaults to the current run. */
export function syncLife(life, run = currentRun(life)) {
  const got = [];
  /* Two passes: Full Box reads the theme stickers, Every Ending reads the endings. */
  for (let pass = 0; pass < 2; pass++) {
    for (const s of STICKERS) if (s.scope === 'life' && !life?.stickers?.[s.id] && met(s, {}, life) && earnSticker(life, s.id, run)) got.push(s.id);
  }
  return got;
}

/* EDITIONS (lane S3b): the stickers the small edition cannot give. A sticker named for an ending reads its row from
 * `when`; these come from a cut game; the Renewal ones need the Sky, which small has for nobody. */
const STICKER_ROW = Object.freeze({ n_toybox: 'toy_box', n_disp: 'dispenser', n_deep: 'mini_deep', n_brk: 'mini_breakout' });
const RENEWAL_STICKERS = new Set(['p_renew', 'p_depth5', 'p_core']);
/** True when this sticker cannot be earned in this edition reading (`ed` from ui/edition.js; none = the whole game). */
export function stickerAsleep(s, ed = null) {
  if (ed?.edition !== 'small') return false;
  if (RENEWAL_STICKERS.has(s.id)) return true;
  const row = STICKER_ROW[s.id] || (String(s.when).startsWith('ending:') ? String(s.when).slice(7) : null);
  return !!row && isCut(row, ed);
}

/** What the book shows: every sticker, except a retired one the player never earned. In small a sticker it cannot give
 *  is never shown as missing; one the save already holds still shows as earned (sleep never hides a record). */
export const shown = (life, ed = null) => STICKERS.filter((s) => (!s.legacy && !s.season && !stickerAsleep(s, ed)) || life?.stickers?.[s.id]);   // lane X: a seasonal sticker (s.season) shows only once earned, like a retired one

/** Book view for one page: [{sticker, run}] with run = 0 for not earned. */
export function pageView(life, pageId, ed = null) {
  return shown(life, ed).filter((s) => s.page === pageId).map((s) => ({ sticker: s, run: life?.stickers?.[s.id] || 0 }));
}

/** Save hygiene: keeps only known sticker ids and known counters. */
export function parseStickers(src) {
  const out = {};
  if (src && typeof src === 'object') for (const [id, n] of Object.entries(src)) if (STICKER_BY_ID[id] && Number.isFinite(n) && n >= 1) out[id] = Math.floor(Math.min(n, 1e6));
  return out;
}
export function parseLifeTally(src) {
  const out = {};
  if (src && typeof src === 'object') for (const k of LIFE_TALLIES) if (Number.isFinite(src[k]) && src[k] > 0) out[k] = Math.floor(Math.min(src[k], 1e9));
  return out;
}

/* ---- the Living Ad sticker is the player's own card (owner 2026-11-10) ----
 * The book reprints it from these few numbers through ui/adcard (mountRunPoster), so the save holds no markup and
 * an imported save cannot smuggle any in. The latest Living Ad run wins. */
const THEMES = THEME_IDS;
const int = (v, hi) => (Number.isFinite(v) ? Math.max(0, Math.min(hi, Math.floor(v))) : 0);
export function cardSnapshot(s, life) {
  const f5 = s?.picks?.f5, second = s?.off?.taste2 ? null : s?.store?.taste2?.theme;
  const t = s?.store?.adcard || {};
  return parseCardSnapshot({ f5, second, seed: s?.seed, total: s?.total, clock: s?.clock, pics: t.pics, golden: t.golden, terms: t.terms, llamas: life?.llamas });
}
export function parseCardSnapshot(v) {
  if (!v || typeof v !== 'object' || !THEMES.includes(v.f5)) return null;
  return {
    f5: v.f5, second: THEMES.includes(v.second) && v.second !== v.f5 ? v.second : null,
    seed: int(v.seed, 2 ** 32), total: int(v.total, 1e300), clock: int(v.clock, 1e12),
    pics: int(v.pics, 1e9), golden: int(v.golden, 1e6), terms: int(v.terms, 1e6), llamas: int(v.llamas, 12),
  };
}
/** The run object ui/adcard's cardModel reads, rebuilt from a snapshot. */
export const snapshotRun = (c) => ({
  ended: { id: 'o_out' },
  picks: { f5: c.f5 }, store: { taste2: c.second ? { theme: c.second } : undefined, adcard: { pics: c.pics, golden: c.golden, terms: c.terms } },
  seed: c.seed, total: c.total, clock: c.clock,
});
