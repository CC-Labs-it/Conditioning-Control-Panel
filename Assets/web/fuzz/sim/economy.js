/* ============================================================================
 * sim/economy.js - the graph-aware economy. Pure: no DOM, no timers; rng and clock are passed in. `mods` is a list of
 * {fps?, click?, wall?, price?, walls?} modifiers, each (value, state, now[, item]) => value, folded in order.
 * The UI registers them through ctx.mod; the route test can pass the same list.
 * ==========================================================================*/

import { ITEMS, BY_ID, FORKS, FORK_OF_LANE } from '../data/items.js';
import { CONFIG } from '../data/config.js';
import { moodOf } from './moods.js';
import { accrueActivities, trunkBoost, RANK_BOUNCE, RANK_TAP, RANK_PASSIVE } from './journey-effects.js';
import { ridersOf } from '../data/folds.js';
import { FATE_BY_ID, SEEDS, setOf, setsFor, herdOpens, HERD_ENDINGS } from '../data/fate.js';
import { EMI_LIFT } from './tap-rate.js';
import { isCut, keptIds, reqFor, sleepsHere, endingSetOpen, expoHole } from '../ui/edition.js';

export const WALL_BASE = 1;

/* EDITIONS (owner 2026-11-22, CONTRACT.md section 6). A run carries the edition reading it plays under (ui/edition.js
 * readEdition) under a Symbol key: JSON leaves it out, so the save is unchanged, and a spread copy keeps it. No reading
 * = the whole game, exactly as before. In small a cut row is never offered, bought or granted, and a cut row the save
 * already owns SLEEPS: it stays in owned, order, store, off and toys, but `has` and `count` answer no, so it neither
 * pays nor counts. The sim never reads the page's edition itself: main.js hands it over. */
const ED = Symbol('edition');
const RULES = Symbol('edition rules');
/** The edition reading this run plays under, or null for the whole game. */
export const runEdition = (s) => s?.[ED] || null;
/** Sets (or clears, with null or a full reading) the run's edition. Call before the first recalc. */
export function setRunEdition(s, ed) {
  if (ed && ed.edition === 'small') s[ED] = ed; else delete s[ED];
  /* The row rules (cut, sleeping, requirements) follow the reading in small AND in a full web run with no Expo (the
   * Llama hole, ui/edition.js expoHole), where the Llama set is cut. runEdition still answers small only. */
  if (ed && (ed.edition === 'small' || expoHole(ed))) s[RULES] = ed; else delete s[RULES];
  return s;
}
/** True when this run plays small and the row is cut there: never offered, and asleep when owned. Lists use this one:
 *  a cut row is gone from every list, while a locked fate row (below) is still shown, locked and by name. */
export const asleep = (s, id) => !!s[RULES] && isCut(id, s[RULES]);
/** True when this run plays small and the row does not PLAY there: a cut row, or a card or ending of a fate set small
 *  keeps locked (ui/edition.js fateLocked: every set but Go Outside). Never offered, bought or granted; owned, it sleeps
 *  (no pay, no count, no mount) and stays in the save. This is the rule for anything that runs; `asleep` for lists. */
export const sleeps = (s, id) => !!s[RULES] && sleepsHere(id, s[RULES]);
/** THE rule for a run that ended on a cut row (the Expo ending, an open visit included) and is loaded in small: it stays
 *  an ended run, shown plain (no take, no show, no resumed visit), and only the player's own New run leaves it. Small
 *  never starts a New run by itself: that would throw away the visit, and small never deletes. */
export const sleepingEnd = (s) => !!s?.ended && sleeps(s, s.ended.id);
/** What a row needs on this run: { req, any } (ui/edition.js reqFor in small, the catalog row itself otherwise). */
export const needsOf = (s, it) => (s[RULES] ? reqFor(it, s[RULES]) : it);

/** prestige: a Renewal Sky run stamp (sim/prestige.js runStamp). Its pay multiplier rides on pace, which every income path
 *  already carries; its price scale and minutes are read by the Journey plan. null = a run that plays as Depth 0.
 *  ed: an edition reading (see above). A small run never takes a stamp: Renewal is full only. */
export function createRun({ pace = 1, mood = null, seed = 1, perk = null, prestige = null, herd = 0, ed = null, later = false } = {}) {
  if (ed?.edition === 'small') prestige = null;
  const s = {
    pace: Math.max(1, Math.min(CONFIG.MAX_PACE, pace)) * (prestige?.pay > 0 ? prestige.pay : 1),
    seed,
    mood,
    later: !!later,    // not the player's first run (a mood no longer says so: moods are optional since 2026-12-01)
    clock: 0,          // ms played: stops on pause, suspend and end
    fuzz: 0,
    total: 0,          // ever earned this run
    taps: 0,
    walls: 0,
    buys: 0,
    owned: { start: 1 },
    order: ['start'],
    picks: {},
    sources: {},
    spent: {},         // ctx.spend by reason
    side: { budget: 0, asked: 0, paid: 0 },  // side money: see sideLump
    toys: {},          // toy budgets, id -> {budget, asked, paid}: see CONFIG.TOY_SHARE
    inc: { k: 0, b: [], sum: 0 },  // recent income in 10 s buckets, caps the toy budgets
    store: {},         // ctx.store per unlock
    off: {},           // Control Panel: unlock id -> 1 while switched off (sim/switches.js)
    endless: false,
    ended: null,       // {id, at}
    base: { fps: 0, click: 1, wall: WALL_BASE },
  };
  if (prestige) s.prestige = prestige;
  /* The Panel (data/fate.js HERD_SETS): the llamas the contract shelters. main.js reads it live from the life save
   * instead (a getter, never saved with the run); harnesses pass it here. */
  if (herd > 0) s.herd = herd;
  setRunEdition(s, ed);
  if (perk && BY_ID[perk] && BY_ID[perk].lane === 'look' && !asleep(s, perk)) { s.owned[perk] = 1; s.order.push(perk); }
  recalc(s);
  return s;
}

export const has = (s, id) => (s.owned[id] || 0) > 0 && !(s[RULES] && sleepsHere(id, s[RULES]));
export const count = (s, id) => (s[RULES] && sleepsHere(id, s[RULES]) ? 0 : s.owned[id] || 0);
export const pick = (s, f) => s.picks[f] || null;

/** Income from what is owned, after the mood. Cached in s.base, rebuilt on every buy. A stacking row pays once:
 *  its count is how many bouncing buttons there are, not how much each wall pays. */
export function recalc(s) {
  let fps = 0, click = 1, wall = WALL_BASE;
  const pay = moodOf(s)?.pay;
  for (const id of s.order) {
    const it = BY_ID[id];
    if (!it || (s[RULES] && sleepsHere(id, s[RULES]))) continue;   // a sleeping row pays nothing
    if (it.fps) fps += pay ? pay(it.fps, it) : it.fps;
    if (it.click) click += pay ? pay(it.click, it) : it.click;
    if (it.wall) wall += pay ? pay(it.wall, it) : it.wall;
  }
  s.base = { fps, click, wall };
  return s.base;
}

/** Each owned row's own per-second pay, exactly as recalc adds it into s.base.fps ({ id: fps }; a sleeping row and a row
 *  with no fps are absent). Its share of base.fps is that row's honest share of the live per-second rate (the passive
 *  pops, ui/passive-pops.js). Pure. */
export function fpsByItem(s) {
  const out = {};
  const pay = moodOf(s)?.pay;
  for (const id of s.order) {
    const it = BY_ID[id];
    if (!it || !it.fps || (s[RULES] && sleepsHere(id, s[RULES]))) continue;
    out[id] = (out[id] || 0) + (pay ? pay(it.fps, it) : it.fps);
  }
  return out;
}

function fold(field, value, s, mods, now, item) {
  if (!mods) return value;
  for (const m of mods) {
    const f = m[field];
    if (!f) continue;
    const next = item ? f(value, s, now, item) : f(value, s, now);
    if (Number.isFinite(next)) value = next;
  }
  return value;
}

/** Modifiers past the knee keep counting, at MOD_SLOPE of their strength: a run stays about 30 minutes whichever stack.
 *  The small constant leaves the first minutes alone, where base pay is a handful. */
const soft = (value, base, knee) => {
  const top = base * knee + 10;
  return value <= top ? value : top + (value - top) * CONFIG.MOD_SLOPE;
};

/* BOUNCING BUTTON RALLY (owner pick 2026-11-29, handoff-1129/tc-phone-cockpit/bounce/NOTES.md): CONFIG.BOUNCE_TUNE picks
 * a row of CONFIG.BOUNCE_TUNES ('rally' is the game; 'off' is the game before it to the last digit). setBounceTune is a
 * door for the measure scripts and tests only (bounce/tools/measure-bounce.mjs): the page never calls it. */
let tune = CONFIG.BOUNCE_TUNES[CONFIG.BOUNCE_TUNE] || CONFIG.BOUNCE_TUNES.off;
/** Switch the candidate by name (or a {growth, rally, rallyStep} row); an unknown name is today's game. */
export function setBounceTune(t) {
  tune = typeof t === 'string' ? CONFIG.BOUNCE_TUNES[t] || CONFIG.BOUNCE_TUNES.off : Object.freeze({ ...CONFIG.BOUNCE_TUNES.off, ...t });
  return tune;
}
export const bounceTune = () => tune;
/** What the passive share of every copy's wall hit is multiplied by when n copies are owned: (1 + growth) ** (n - 1).
 *  1 with growth off. */
export const copyGrowth = (n, t = tune, journey = false) => { const g = journey && Number.isFinite(t.journeyGrowth) ? t.journeyGrowth : t.growth; return g > 0 && n > 1 ? (1 + g) ** (n - 1) : 1; };
/** The rally strength a run plays: journeyRally in a Journey run (its prices follow its income), rally otherwise. */
export const rallyPer = (journey = false, t = tune) => (journey && Number.isFinite(t.journeyRally) ? t.journeyRally : t.rally) || 0;
/** The highest rally multi a copy can carry with n copies owned: 1 + strength * n. 1 with the rally off. */
export const rallyCap = (n, t = tune, journey = false) => { const k = rallyPer(journey, t); return k > 0 && n > 0 ? 1 + k * n : 1; };
/** One copy's rally after one wall hit: present (the player pressed in the last RALLY_PRESENT_S) climbs rallyStep, a
 *  corner jumps to the cap, an absent player falls rallyStep. Always within [1, cap]; cap is rates().rally (or give n
 *  and journey). Pure: the page keeps m per copy. */
export function rallyStep(m, { cap = null, n = 0, journey = false, present = false, corner = false } = {}, t = tune) {
  if (!(cap > 0)) cap = rallyCap(n, t, journey);
  const cur = Number.isFinite(m) ? Math.min(cap, Math.max(1, m)) : 1;
  if (cap <= 1) return 1;
  if (!present) return Math.max(1, cur - t.rallyStep);
  return corner ? cap : Math.min(cap, cur + t.rallyStep);
}

/* COPY PRICE (round ten, owner on his iPhone: "The bouncing buttons cost too little (im at 8 and yet they only cost a few
 * hundreds)"). The catalog's copy price is 3 x 1.5^n, so by the twelfth it is 416 at a point where everything else costs a
 * minute of income, and a copy pays itself back in seconds. A copy's pay grows with per-second income (its passive share)
 * while that price does not, so no fixed ratio keeps it a decision for the whole run. With copyPayback on the tune row, a
 * copy from the second on costs at least copyPayback seconds of the income-paced part of what it adds for a player who
 * stays at the full rally, read from the base numbers (no timed buffs, so the price moves only when a purchase moves income). The first copy and
 * the Journey keep their prices; 'off' has no copyPayback and is the game before, to the last digit. */
/** What the (n+1)th copy adds per second for a present player at the full rally, from base numbers. */
export function copyGain(s, n, t = tune) {
  const k = rallyPer(false, t), cap = (m) => (k > 0 && m > 0 ? 1 + k * m : 1);
  const share = s.base.fps * CONFIG.BOUNCE_PASSIVE_SHARE;
  return CONFIG.WALLS_PER_STRAY * (s.base.wall + share * ((n + 1) * cap(n + 1) * copyGrowth(n + 1, t) - n * cap(n) * copyGrowth(n, t)));
}
/** The floor a further copy's price stands on: copyPayback seconds of the part of copyGain that keeps pace with income
 *  (the passive share and its rally; the flat wall pay is left to the old 1.5^n curve, so the opening is the game before
 *  round ten). 0 with no copyPayback, for the first copy and in a Journey. */
export const copyFloor = (s, n, t = tune) => (t.copyPayback > 0 && n >= 1 && !s.store?.journey ? t.copyPayback * (copyGain(s, n, t) - CONFIG.WALLS_PER_STRAY * s.base.wall) : 0);

/* COPY WORTH (round twelve, owner pick "Earn more, cost more"): copyRatio replaces the row's 1.5 per copy in the plain
 * shop, so copy n is priced like the tiles on offer when the run reaches it, and the row's growth makes each further copy
 * lift the income-linked share of every copy (journeyGrowth keeps the Journey as it was). */
/** The curve price of the (n+1)th copy before the floor and the moods: 3 x PRICE_SCALE x tune.price x ratio^n. */
export function copyCurve(s, n, t = tune) {
  const it = BY_ID.stray, journey = !!s.store?.journey;
  const ratio = !journey && t.copyRatio > 0 ? t.copyRatio : it.grow.ratio;
  return it.cost * CONFIG.PRICE_SCALE * (journey ? 1 : t.price || 1) * Math.pow(ratio, n);
}
/** Is the next copy priced by the floor rather than by the curve? */
export function copyOnFloor(s, t = tune) {
  const n = count(s, 'stray');
  return copyFloor(s, n, t) >= copyCurve(s, n, t);
}
/** The reference player's copy rule (sim/route.js). The rule before round ten: one copy's hit pay is back within
 *  CONFIG.STRAY_PAYBACK_S. With copyPayback it also takes a copy priced by the floor, as it takes any other buy it can
 *  afford (that copy pays back in copyPayback seconds, the range of the shop's other buys), so the opening, where the
 *  1.5^n curve still prices the copies, is played as before. */
export function takesCopy(s, c, rate, t = tune) {
  /* Round twelve: with copyTake the reference player treats a copy like any other buy, taking it when what it adds pays
   * it back within copyTake seconds (the range of the shop's other buys, 220 to 360 s). */
  if (t.copyTake > 0 && !s.store?.journey) return c / Math.max(1e-9, copyGain(s, count(s, 'stray'), t)) <= t.copyTake;
  if (c / Math.max(0.01, rate.walls * rate.bounce) < CONFIG.STRAY_PAYBACK_S) return true;
  return t.copyPayback > 0 && !s.store?.journey && copyOnFloor(s, t);
}

/** Everything that decides income right now. walls = hits per second per bouncing button. bounce is what one copy's
 *  wall hit pays a present player: with a rally candidate on, at its full rally (rallyCap); `rally` is that cap. */
export function rates(s, mods = null, now = s.clock) {
  const mood = moodOf(s);
  let bounceShare = CONFIG.BOUNCE_PASSIVE_SHARE, tapShare = CONFIG.ROUND_TAP_PASSIVE_SHARE, passiveBonus = 0;
  const journey = s.store.journey;
  if (journey) {
    const { ranks, specs } = journey;
    bounceShare += RANK_BOUNCE * (ranks.stray || 0);
    tapShare += RANK_TAP * (ranks.rounded || 0);
    if (specs.spec_rebounds === 'steady') bounceShare += .002;
    if (specs.spec_mix === 'bounce') bounceShare += .002;
    if (specs.spec_mix === 'tap') tapShare += .002;
    const passiveRanks = (ranks.ticker || 0) + (ranks.e_spiral || 0) + (ranks.a_hum || 0);
    passiveBonus = s.base.fps * RANK_PASSIVE * passiveRanks;
  }
  if (journey) { tapShare += CONFIG.JOURNEY_TAP_SHARE; for (const id of CONFIG.TAP_SHARE_LOOKS) if (has(s, id)) tapShare += CONFIG.TAP_SHARE_PER_LOOK; }
  /* Timed buffs fold after the knee, so they multiply in full (see CONFIG.MOD_FPS_KNEE). So do `post` mods: the
   * player's own permanent Renewal Sky multipliers (ui/unlocks/prestige/boosts.js), which awayRate keeps. */
  const steady = mods && mods.some((m) => m.timed || m.post) ? mods.filter((m) => !m.timed && !m.post) : mods;
  const timed = steady === mods ? null : mods.filter((m) => m.timed || m.post);
  const fps = Math.max(0, fold('fps', soft(fold('fps', s.base.fps, s, steady, now), s.base.fps, CONFIG.MOD_FPS_KNEE), s, timed, now));
  const click = Math.max(0, fold('click', soft(fold('click', s.base.click, s, steady, now), s.base.click, CONFIG.MOD_CLICK_KNEE), s, timed, now));
  const wall = Math.max(0, fold('wall', s.base.wall, s, mods, now));
  /* A click buff also multiplies the share of passive pay a manual tap carries; so do per-second and wall buffs the rank
   * bonuses (a rank pays in seconds of base pay, so a Renewal Sky multiplier must reach it too). */
  const clickBuff = timed ? fold('click', 1, s, timed, now) : 1;
  const fpsBuff = timed && passiveBonus ? fold('fps', 1, s, timed, now) : 1;
  const wallBuff = timed ? fold('wall', 1, s, timed, now) : 1;
  /* The late trunk shows multiply every income path after everything else (sim/journey-effects.js trunkBoost). */
  const boost = trunkBoost(s);
  const copies = count(s, 'stray'), rally = rallyCap(copies, tune, !!journey);
  return {
    fps: (fps + passiveBonus * fpsBuff) * boost, click: click * boost, wall: wall * boost,
    manualClick: (click + (click > 0 && has(s, 'rounded') ? s.base.fps * tapShare * clickBuff : 0)) * boost,
    /* The candidates scale only the share of per-second pay a hit carries, the part that keeps pace with income: the
     * flat wall pay is what matters early and stays as it is (measured: scaling the whole hit made early copies 38% of
     * income and the greedy route bought all twelve by minute 7). */
    bounce: (wall + (wall > 0 && has(s, 'stray') ? s.base.fps * bounceShare * wallBuff * copyGrowth(copies, tune, !!journey) * rally : 0)) * boost,
    walls: Math.max(0, fold('walls', CONFIG.WALLS_PER_STRAY * (mood?.walls || 1), s, mods, now)),
    rally,
  };
}

/** A lead's price carries every rider it still brings (data/folds.js). Every price follows CONFIG.PRICE_SCALE. */
export function price(s, id, mods = null, now = s.clock) {
  const it = BY_ID[id];
  if (!it) return Infinity;
  let v = unitPrice(s, it, mods, now);
  for (const r of ridersFor(s, id)) v += unitPrice(s, BY_ID[r], mods, now);
  return Math.max(0, Math.round(v));
}

/** The riders a purchase of id would bring right now. */
export const ridersFor = (s, id) => (s[RULES] ? keptIds(ridersOf(id), s[RULES]) : ridersOf(id)).filter((r) => !has(s, r) && BY_ID[r]);

/** The scale comes first, so a mood or an unlock that sets a price has the last word. */
function unitPrice(s, it, mods, now) {
  /* The rally's own retune of the plain shop's prices (the Journey plans its prices from its income instead). */
  let v = it.cost * CONFIG.PRICE_SCALE * (s.store?.journey ? 1 : tune.price || 1);
  if (it.id === 'stray') v = copyCurve(s, count(s, it.id));
  else if (it.grow) v *= Math.pow(it.grow.ratio, count(s, it.id));
  if (it.id === 'stray') v = Math.max(v, copyFloor(s, count(s, it.id)));   // round ten: a copy costs what it pays back
  return adjustPrice(s, it, v, mods, now);
}

export function adjustPrice(s, it, v, mods, now = s.clock) {
  const mp = moodOf(s)?.price;
  if (mp) v = mp(v, it);
  v = fold('price', v, s, mods, now, it);
  return Math.max(0, v);
}

const laneOpen = (s, it) => { const f = FORK_OF_LANE[it.lane]; return !f || s.picks[f] === it.lane; };
const canHaveMore = (s, it) => (it.grow ? count(s, it.id) < it.grow.max : !has(s, it.id));

/** Parents owned, right lane, not owned yet, and the run's fate allows it: the plain rule, before the one-ending rule below. */
function reached(s, it) {
  if (it.group !== 'run' || it.id === 'start' || s.ended) return false;
  if (s[RULES] && sleepsHere(it.id, s[RULES])) return false;   // small: a cut row or a locked fate row is never on offer
  if (!laneOpen(s, it) || !canHaveMore(s, it) || !fateAllows(s, it)) return false;
  const n = needsOf(s, it);
  return n.req.every((q) => has(s, q)) && (!n.any || n.any.some((q) => has(s, q)));
}

/* FATE CARDS (owner 2026-11-10, handoff-1110/TC-FATE-CARDS-BRIEF.md). Six ending sets of 4 cards and an ending
 * (data/fate.js). Before a pick only seeds are on offer: the open sets' seeds and the seed of the set for the first theme
 * (f5). The first seed bought is the run's fate: from then on only that set's cards and its ending ever open. Derived
 * from the purchase order, so nothing new is saved. */
export function fateOf(s) {
  /* Small: a seed of a locked set (a full save opened here) sleeps and picks nothing, so the run falls to Go Outside. */
  for (const id of s.order) if (SEEDS.includes(id) && !sleeps(s, id)) return setOf(id);
  return null;
}
/** THE FUNNEL (owner 2026-11-24): the fate sets a FULL run with these picks would be offered (data/fate.js setsFor, the
 *  theme set once Pick a Theme chose a theme that has one) that this edition keeps locked: [{ id, end, seed }] in
 *  FATE_SETS order. Empty in the full edition, and for any set small cuts outright (the Llama Expo is a cut part, not a
 *  locked ending). The page shows these by name, locked, and their press leads to the full game. Pure. */
export function teasedSets(s, ed = runEdition(s)) {
  if (ed?.edition !== 'small') return [];
  return setsFor(s?.picks?.f5 || null)
    .filter((set) => !endingSetOpen(set.id, ed) && !isCut(set.cards[0], ed) && !isCut(set.end, ed))
    .map((set) => Object.freeze({ id: set.id, end: set.end, seed: set.cards[0] }));
}
function fateAllows(s, it) {
  if (!it.fate) return true;
  const picked = fateOf(s);
  if (picked) return it.fate === picked;
  if (it.step !== 1) return false;
  const set = FATE_BY_ID[it.fate];
  if (!herdOpens(set, s.herd)) return false;   // The Panel: only a full pen (life.llamas) sees its seed
  return !set?.theme || s.picks.f5 === set.theme;
}

/* ONE ENDING A RUN (owner 2026-11-10: "only 1 ending should pop up and only at the end of the run"). The ending held for
 * this run is the picked set's ending; before a pick there is none, and no ending is offered (no silent fallback). It is
 * offered only once the main path is done (Drop's old parents owned) and no other ending is ever offered. Retired from
 * the shop (owner 2026-11-10; perks, cards and stickers stay for players who already have them): Endless Mode, Drop, and
 * the theme and Premium endings that lost their set (Count Up, The Debut, Lost Key, Redacted, Flatline, Lifetime Plan). */
export const OFF_SHELF = new Set(['onemore', 'drop', 'tr_end', 'si_end', 'lo_end', 'ce_end', 'in_end', 'p_life']);
/** The endings gallery (ui/recap/recap.js): every ending on offer, plus any the player already has. A herd ending (The
 *  Panel) stays secret until seen, and in small a cut ending (the Expo) is never listed as a goal. */
export const galleryIds = (ids, got, s) => ids.filter((eid) => (!OFF_SHELF.has(eid) && !HERD_ENDINGS.includes(eid) && !asleep(s, eid)) || got.has(eid));
export const mainPathDone = (s) => needsOf(s, BY_ID.drop).req.every((q) => has(s, q));
export function heldEnding(s) {
  const set = FATE_BY_ID[fateOf(s)];
  return set ? set.end : null;
}

/** On offer ignoring price: right lane for the picks made, parents owned, not already owned; an ending only as above. */
export function isOpen(s, it) {
  if (!reached(s, it)) return false;
  if (it.kind !== 'end') return true;
  return !OFF_SHELF.has(it.id) && mainPathDone(s) && heldEnding(s) === it.id;
}

/** Shuffled Shop: from the second run on (s.later; an old save's mood also means not the first), open side rows sort by a price scaled per run. */
const sideKey = (s, x) => ((s.later || s.mood) && x.it.lane === 'side' ? x.c * (0.3 + ((Math.imul(s.seed ^ x.it.cost, 2654435761) >>> 0) / 2 ** 32) * 1.6) : x.c);

export const openItems = (s, mods = null) => ITEMS.filter((it) => isOpen(s, it))
  .map((it) => ({ it, c: price(s, it.id, mods) }))
  .sort((a, b) => sideKey(s, a) - sideKey(s, b) || a.it.cost - b.it.cost)
  .map((x) => x.it);

/** The next row on the main path: always in sight, always one press away. */
export function goal(s) {
  if (s.ended) return null;
  for (const it of ITEMS) {
    if (it.lane !== 'trunk' || it.group !== 'run' || has(s, it.id) || sleeps(s, it.id)) continue;
    /* Spiral Overlay waits for a fate seed (its `any`): until one is bought there is no goal, the seeds are the shop. */
    if (it.kind !== 'end') { const any = needsOf(s, it).any; return !any || any.some((q) => has(s, q)) ? it : null; }
    const held = BY_ID[heldEnding(s)];   // one ending a run: the held ending takes the main path's last place
    return held && isOpen(s, held) ? held : null;
  }
  return null;
}

/** A row shows once the player has earned most of its price: strangers read what they can nearly have. */
export const revealed = (s, cost) => cost <= Math.max(8, s.total * 1.5);

/** BENCH TALLY (the speedrun's counter): rows owned against rows this run can own, as { owned, can }. Rows are the
 *  run's plain items (endings, forks and Start left out; a stacking row counts once). `can` is what is owned plus what is
 *  still reachable for the picks and fate so far, where an unpicked fork counts its biggest lane and an unpicked fate its
 *  biggest set, so the number never promises two lanes of one fork. Pure. */
export function ownableTally(s) {
  const runRow = (it) => it.kind === 'item' && it.group === 'run' && it.id !== 'start' && !OFF_SHELF.has(it.id);
  const owned = ITEMS.filter((it) => runRow(it) && has(s, it.id)).length;
  const fate = fateOf(s);
  const laneOk = (it) => { const f = FORK_OF_LANE[it.lane]; return !f || !s.picks[f] || s.picks[f] === it.lane; };
  const fateOk = (it) => !it.fate || (fate ? it.fate === fate : fateAllows({ ...s, order: [] }, { ...it, step: 1 }));
  const cand = ITEMS.filter((it) => runRow(it) && !sleeps(s, it.id) && laneOk(it) && fateOk(it));
  const can = new Set(cand.filter((it) => has(s, it.id)).map((it) => it.id));
  const ok = (id) => has(s, id) || can.has(id) || (BY_ID[id]?.kind === 'fork' && !sleeps(s, id));
  for (let grew = true; grew;) {
    grew = false;
    for (const it of cand) {
      if (can.has(it.id)) continue;
      const n = needsOf(s, it);
      if (n.req.every(ok) && (!n.any || n.any.some(ok))) { can.add(it.id); grew = true; }
    }
  }
  /* an unpicked fork: only its biggest lane; an unpicked fate: only its biggest set (owned rows always stay) */
  const drop = new Set();
  for (const [f, fork] of Object.entries(FORKS)) {
    if (s.picks[f]) continue;
    const sizes = Object.keys(fork.opts).map((lane) => [lane, cand.filter((it) => it.lane === lane && can.has(it.id) && !has(s, it.id))]);
    sizes.sort((a, b) => b[1].length - a[1].length);
    for (const [, rows] of sizes.slice(1)) for (const it of rows) drop.add(it.id);
  }
  if (!fate) {
    const sets = new Map();
    for (const it of cand) if (it.fate && can.has(it.id) && !has(s, it.id)) (sets.get(it.fate) || sets.set(it.fate, []).get(it.fate)).push(it.id);
    const bySize = [...sets.values()].sort((a, b) => b.length - a.length);
    for (const ids of bySize.slice(1)) for (const id of ids) drop.add(id);
  }
  return { owned, can: owned + [...can].filter((id) => !has(s, id) && !drop.has(id)).length };
}

/** The rolling window: the goal plus the next few by price. */
export function shopWindow(s, mods = null, size = 6, featured = []) {
  const g = goal(s);
  const rest = openItems(s, mods).filter((it) => it !== g && revealed(s, price(s, it.id, mods)));
  if (featured.length) rest.sort((a, b) => Number(featured.includes(b.id)) - Number(featured.includes(a.id)));
  const cap = size;   // no mood shrinks the shop (owner 2026-12-01)
  return { goal: g, rows: rest.slice(0, cap), more: Math.max(0, rest.length - cap) };
}

function credit(s, amount, source) {
  s.fuzz += amount; s.total += amount;
  s.sources[source] = (s.sources[source] || 0) + amount;
  return amount;
}

export const lump = (s, amount, source = 'lump') => credit(s, Math.max(0, amount), source);

/* BENCH SPEED (2026-11-30, the phone bench's speedrun, handoff-1129/tc-phone-cockpit/fix9/NOTES.md "Speedrun on the
 * bench"): a multiplier on every planned income (taps, walls, per-second pay, and through them the side money and toy
 * budgets), so a tester can reach late screens fast. It lives in this module only, never in a run or a save, and is 1
 * until set. Only window.fuzz.speed sets it, and main.js hands that door out only on a tune host (ui/dev-speed.js). */
export const DEV_SPEEDS = Object.freeze([1, 10, 100]);
let devSpeed = 1;
/** Set the bench speed: 1, 10 or 100 (anything else is 1). Answers what is now in force. */
export function setDevSpeed(n) { devSpeed = DEV_SPEEDS.includes(n) ? n : 1; return devSpeed; }
export const devSpeedNow = () => devSpeed;

/** Planned income: taps, walls, per-second pay. Each bit also fills the side money budget and the toy budgets. */
export function earn(s, amount, source = 'earn') {
  if (devSpeed !== 1) amount *= devSpeed;
  s.side.budget += amount * CONFIG.SIDE_SHARE;
  accrueToys(s, amount);
  return credit(s, amount, source);
}

/* ---- toy budgets (CONFIG.TOY_SHARE) ---- */
const TOY_SHARES = Object.entries(CONFIG.TOY_SHARE);
const INC_BUCKET_MS = 10000;
const INC_BUCKETS = Math.max(1, Math.round(CONFIG.TOY_CAP_S * 1000 / INC_BUCKET_MS));

/** True when ctx.pay from this source draws on its own toy budget instead of the shared side money. */
export const isToySource = (source) => Object.hasOwn(CONFIG.TOY_SHARE, source);

/** One toy's budget: {budget, asked, paid}, the same sum the shared side money keeps, but for that toy alone. */
export function toyPot(s, id) {
  s.toys ||= {};
  return (s.toys[id] ||= { budget: 0, asked: 0, paid: 0 });
}

/** Income of the last TOY_CAP_S of play, in INC_BUCKET_MS buckets on the run clock (paused time earns nothing). */
function recentIncome(s, amount) {
  const w = (s.inc ||= { k: 0, b: [], sum: 0 });
  const k = Math.floor((s.clock || 0) / INC_BUCKET_MS);
  if (k !== w.k) {
    if (k < w.k || k - w.k >= INC_BUCKETS) { w.b = []; w.sum = 0; }
    else for (let j = w.k + 1; j <= k; j++) { const i = j % INC_BUCKETS; w.sum -= w.b[i] || 0; w.b[i] = 0; }
    w.k = k;
  }
  const i = k % INC_BUCKETS;
  w.b[i] = (w.b[i] || 0) + amount;
  w.sum = Math.max(0, w.sum + amount);
  return w.sum;
}

/** Fills each owned, switched-on toy's budget with its share of this income, up to TOY_CAP_S of its share of recent
 *  income unspent. A toy not owned or switched off in the Control Panel gets nothing, and nothing it misses goes elsewhere. */
function accrueToys(s, amount) {
  if (!(amount > 0)) return;
  const recent = recentIncome(s, amount);
  for (const [id, share] of TOY_SHARES) {
    if (!(s.owned?.[id] > 0) || s.off?.[id] || asleep(s, id)) continue;
    const fresh = !s.toys?.[id];
    const t = toyPot(s, id), cap = share * recent;
    /* A toy just bought starts with TOY_START_S of its share, so its first coin or spin is not a dud. */
    if (fresh) t.budget = cap * Math.min(1, CONFIG.TOY_START_S / CONFIG.TOY_CAP_S);
    if (t.budget - t.paid < cap) t.budget = Math.min(t.budget + amount * share, t.paid + cap);
  }
}

/** What one toy prize pays: like the shared side money, every ask of this toy gets the same part of it while the toy asks
 *  for more than its budget, never more than the budget it has left, and never under SIDE_FLOOR of the ask. */
function quoteToy(s, ask, source) {
  const t = s.toys?.[source] || { budget: 0, asked: 0, paid: 0 };
  const requested = t.asked + ask;
  const fair = requested > 0 ? ask * Math.min(1, t.budget / requested) : 0;
  return Math.max(Math.min(fair, Math.max(0, t.budget - t.paid)), ask * CONFIG.SIDE_FLOOR);
}

/** Side money. Every prize asks for a sum, usually seconds of the player's rate. While all prizes together ask for less than
 *  the budget each pays in full; past it each pays the same part of its ask, so a golden prize stays ten scratches. A source
 *  in CONFIG.SIDE_WEIGHT counts as more of itself on both sides of that sum: it keeps a bigger part of its ask, and takes it
 *  even when the rest of the budget has just gone. Its part can never be more than all the budget there is, so the others
 *  fall to the floor for a moment and the sum still holds. */
export function quoteSideLump(s, amount, source = 'lump') {
  const ask = Number.isFinite(amount) ? Math.max(0, amount) : 0;
  if (CONFIG.FULL_PRIZE_SOURCES.includes(source)) return ask;
  if (isToySource(source)) return quoteToy(s, ask, source);
  const g = s.side;
  const w = CONFIG.SIDE_WEIGHT[source] || 1;
  const requested = g.asked + ask * w;
  const fair = requested > 0 ? ask * Math.min(1, w * g.budget / requested) : 0;
  const paid = w > 1 ? fair : Math.min(fair, Math.max(g.budget - g.paid, ask * CONFIG.SIDE_FLOOR));
  return Math.max(paid, ask * CONFIG.SIDE_FLOOR);
}

export function sideLump(s, amount, source = 'lump') {
  const got = quoteSideLump(s, amount, source);
  const ask = Number.isFinite(amount) ? Math.max(0, amount) : 0;
  if (isToySource(source)) {
    const t = toyPot(s, source);
    t.asked += ask; t.paid += got;
  } else if (!CONFIG.FULL_PRIZE_SOURCES.includes(source)) {
    s.side.asked += ask * (CONFIG.SIDE_WEIGHT[source] || 1);
    s.side.paid += got;
  }
  return credit(s, got, source);
}

/** Takes from the bank, never below zero, and answers what it took. No debt. Pace does not apply: it is the player's money. */
export function spend(s, amount, reason = 'spent') {
  const took = Math.min(s.fuzz, Number.isFinite(amount) ? Math.max(0, amount) : 0);
  s.fuzz -= took;
  s.spent[reason] = (s.spent[reason] || 0) + took;
  return took;
}

export function tap(s, mods = null, now = s.clock, auto = false, mult = 1) {
  s.taps += 1;
  const rate = rates(s, mods, now);
  /* mult: the EMI button's bell curve (sim/tap-rate.js). Manual presses only, never under the base, capped at its peak. */
  const bell = auto ? 1 : Math.min(1 + EMI_LIFT, Math.max(1, Number.isFinite(mult) ? mult : 1));
  return earn(s, (auto ? rate.click : rate.manualClick) * s.pace * bell, 'tap');
}

/** What one copy's wall hit pays at rally multi m (held within [1, rate.rally]): the flat wall pay plus the share part
 *  at m of its full rally. rate.bounce is the same at m = rally. With the rally off it is rate.bounce. */
export function hitAt(rate, m = 1) {
  if (!(rate.rally > 1)) return rate.bounce;
  const k = Math.min(rate.rally, Math.max(1, Number.isFinite(m) ? m : 1));
  return rate.wall + (rate.bounce - rate.wall) * k / rate.rally;
}

/** The honest multi of a copy at rally m: what its hit pays against what it would pay with no rally (1 when nothing). */
export function rallyRatio(rate, m = 1) {
  const plain = hitAt(rate, 1);
  return plain > 0 ? hitAt(rate, m) / plain : 1;
}

/** multi: the hitting copy's rally (rallyStep); with the rally off it changes nothing. out (optional) receives
 *  { ratio }: this hit's pay against the same hit at x1, corner jackpot included, the number the tag may show. */
export function wallHit(s, mods = null, now = s.clock, owner = 'stray', corner = false, multi = 1, out = null) {
  s.walls += 1;
  const rate = rates(s, mods, now);
  const jackpot = corner && owner === 'stray' && rate.wall > 0 && s.store.journey?.specs?.spec_rebounds === 'corner' ? s.base.fps * .2 : 0;
  const hit = owner === 'stray' ? hitAt(rate, multi) : rate.wall;
  if (out) { const plain = (owner === 'stray' ? hitAt(rate, 1) : rate.wall) + jackpot; out.ratio = plain > 0 ? (hit + jackpot) / plain : 1; }
  return earn(s, (hit + jackpot) * s.pace, 'wall');
}

/** Advance the game clock and pay the per-second income. */
export function tick(s, dtMs, mods = null) {
  if (s.ended) return 0;
  s.clock += dtMs;
  /* The collect banks grow with the player's permanent multipliers (`post` mods: the Renewal Sky), never a short buff. */
  if (s.store.journey) accrueActivities(s, dtMs / 1000, mods ? fold('fps', 1, s, mods.filter((m) => m.post), s.clock) : 1);
  return earn(s, rates(s, mods, s.clock).fps * s.pace * (dtMs / 1000), 'fps');
}

/** Per-second pay for time away with the page open. Timed buffs never count, and neither does a bonus that runs out on
 *  the run clock (a graded review, a paid paywall): the rate is the lower of now and the same run AWAY_CAP_MS later, so a
 *  bonus that grows while nobody touches anything stays where it was. */
export function awayRate(s, mods = null) {
  if (s.ended) return 0;
  const steady = mods ? mods.filter((m) => !m.timed) : mods;
  const later = { ...s, clock: s.clock + CONFIG.AWAY_CAP_MS };
  return Math.max(0, Math.min(rates(s, steady, s.clock).fps, rates(later, steady, later.clock).fps));
}

/** Pays ms of away time at awayRate. Away is not play: the run clock, the activity banks and the side money budget stay
 *  where they are, so nothing timed burns down and no prize pays bigger for it. Counted with the per-second pay. */
/** One absence pays at most this: AWAY_CAP_MS, raised by an `awayCap` mod (Night Shift). */
export const awayCap = (s, mods) => fold('awayCap', CONFIG.AWAY_CAP_MS, s, mods);

export function away(s, mods, ms) {
  const t = Number.isFinite(ms) ? Math.min(awayCap(s, mods), Math.max(0, ms)) : 0;
  if (!t || s.ended) return 0;
  return lump(s, fold('away', awayRate(s, mods), s, mods, s.clock) * s.pace * (t / 1000), 'fps');
}

/** A plain buy. A fork answers {reason:'fork'}: take it with choose(). */
export function buy(s, id, mods = null, fixedCost) {
  const it = BY_ID[id];
  if (!it) return { ok: false, reason: 'unknown' };
  if (!isOpen(s, it)) return { ok: false, reason: 'closed' };
  if (it.kind === 'fork') return { ok: false, reason: 'fork' };
  const cost = fixedCost ?? price(s, id, mods);
  if (s.fuzz < cost) return { ok: false, reason: 'short', cost };
  s.fuzz -= cost;
  const riders = ridersFor(s, id);
  add(s, id);
  for (const r of riders) add(s, r, false);
  if (it.kind === 'end') {
    if (id === 'onemore') s.endless = true;
    else s.ended = { id, at: s.clock };
  }
  return { ok: true, item: it, count: count(s, id), cost, riders };
}

/** A fork costs nothing to take; it only needs its cost reached. The lanes not picked stay locked this run. */
export function choose(s, forkId, lane, mods = null, threshold, funds = s.fuzz) {
  const it = BY_ID[forkId], f = FORKS[forkId];
  if (!it || !f || !f.opts[lane]) return { ok: false, reason: 'unknown' };
  if (!isOpen(s, it)) return { ok: false, reason: 'closed' };
  if (funds < (threshold ?? price(s, forkId, mods))) return { ok: false, reason: 'short' };
  s.picks[forkId] = lane;
  add(s, forkId);
  return { ok: true, item: it, lane };
}

/** A rider comes with its lead's purchase: it is owned, but it is not a purchase of its own. */
function add(s, id, purchase = true) {
  s.owned[id] = (s.owned[id] || 0) + 1;
  if (!s.order.includes(id)) s.order.push(id);
  if (purchase) s.buys += 1;
  recalc(s);
}

/** Dev door: own an item and everything above it, free. Picks the lanes its parents need. Answers the ids it added. */
export function grant(s, id, added = []) {
  const it = BY_ID[id];
  if (!it || it.group !== 'run' || has(s, id) || sleeps(s, id)) return added;
  const f = FORK_OF_LANE[it.lane];
  if (f) {
    if (s.picks[f] && s.picks[f] !== it.lane) return added;
    s.picks[f] = it.lane;
    grant(s, f, added);
  }
  /* A fate card or ending: only the run's own set, and a theme set picks its theme first (data/fate.js). */
  if (it.fate) {
    const picked = fateOf(s), theme = FATE_BY_ID[it.fate]?.theme;
    if (picked && picked !== it.fate) return added;
    if (theme) {
      if (s.picks.f5 && s.picks.f5 !== theme) return added;
      s.picks.f5 = theme;
      grant(s, 'f5', added);
    }
  }
  const n = needsOf(s, it);
  for (const q of n.req) grant(s, q, added);
  /* A row that needs one of several (Spiral Overlay needs a seed): the run's own set's seed, else the first one. */
  if (n.any?.length && !n.any.some((q) => has(s, q))) {
    const own = FATE_BY_ID[fateOf(s)]?.cards[0];
    const pickAny = n.any.includes(own) ? own : n.any.find((q) => !BY_ID[q]?.fate || !FATE_BY_ID[BY_ID[q].fate].theme || FATE_BY_ID[BY_ID[q].fate].theme === s.picks.f5) || n.any[0];
    grant(s, pickAny, added);
  }
  if (it.kind === 'fork' && !s.picks[id]) s.picks[id] = Object.keys(FORKS[id].opts)[0];
  add(s, id);
  added.push(id);
  return added;
}

/** The route as lanes picked, in fork order. */
export const routeOf = (s) => Object.keys(FORKS).map((f) => s.picks[f]).filter(Boolean);
