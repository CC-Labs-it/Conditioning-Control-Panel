/* ============================================================================
 * sim/save.js - one versioned save string: the run (gone at New run) and the lifetime (kept). localStorage in the
 * browser, a plain string anywhere else. Parsing never throws and never trusts the input: unknown ids are dropped,
 * numbers clamped. A v1 save (the old ladder) reads as no save.
 * ==========================================================================*/

import { ITEMS, BY_ID, FORKS } from '../data/items.js';
import { CONFIG } from '../data/config.js';
import { createRun, recalc, runEdition } from './economy.js';
import { MOODS } from './moods.js';
import { cleanOff } from './switches.js';
import { setupJourney } from './journey-effects.js';
import { createPrestige, parsePrestige, parseStamp } from './prestige.js';
import { cardSnapshot, parseCardSnapshot, parseLifeTally, parseStickers, restoreSeason, syncLife } from './stickers.js';
import { sleepsHere } from '../ui/edition.js';
import { cleanVersion } from '../ui/notes-model.js';
import { cleanChoice } from '../ui/picture-choice.js';

// The playable preview has its own persistent slot, including both save import paths.
const params = new URLSearchParams(globalThis.location?.search);
export const JOURNEY_PREVIEW = params.get('preview') === 'journey';
export const PLAYER_PREVIEW = JOURNEY_PREVIEW || params.get('preview') === 'player';
const slot = /^[a-z0-9_-]{1,40}$/i.test(params.get('slot') || '') ? params.get('slot') : 'default';
export const SAVE_KEY = JOURNEY_PREVIEW ? 'fuzz.preview.journey.v1.' + slot : PLAYER_PREVIEW ? 'fuzz.preview.player.save.v2' : 'fuzz.save.v2';
export const SAVE_VERSION = 2;
export const SAVE_EVERY_MS = 5000;

export const ENDING_IDS = Object.freeze(ITEMS.filter((i) => i.kind === 'end').map((i) => i.id));

const num = (v, lo = 0, hi = Number.MAX_SAFE_INTEGER) => (Number.isFinite(v) ? Math.min(hi, Math.max(lo, v)) : lo);
const obj = (v) => (v && typeof v === 'object' && !Array.isArray(v) ? v : {});
/** ctx.store: one plain object per unlock. Anything else would throw inside that unlock. */
const stores = (v) => Object.fromEntries(Object.entries(obj(v)).filter(([, x]) => x && typeof x === 'object' && !Array.isArray(x)));

/** What outlives a run: every ending seen, what the After lane needs. */
export function createLife() {
  return {
    age: false,        // said yes to the age box at least once (it is asked again on every load)
    contract: false,   // signed the long contract; later visits get the short update window
    updates: 0,        // update windows accepted: picks the next llama line
    llamas: 3,         // llamas sheltered by the contract (3, plus one per opt-out, up to 12): the Living Ad card
    runs: 0,           // runs finished
    endings: {},       // ending id -> times seen
    seen: {},          // unlock id -> 1, ever owned
    routes: [],        // last runs, newest first: {route, ending, ms}
    bestMs: 0,
    perk: null,        // a Look the next run starts owning
    store: {},         // ctx.store for After lane entries
    prestige: createPrestige(),  // Renewal Sky: depth, Stardust, stars (sim/prestige.js)
    stickers: {},      // Sticker Book: sticker id -> the run it was first earned in (sim/stickers.js)
    tally: {},         // lifetime counters the book reads (golden, terms, wakeRuns)
    adcard: null,      // the latest Living Ad card, as numbers: the book reprints it (sim/stickers.js cardSnapshot)
    notesRead: null,   // the newest changelog version this player has read (ui/notes-model.js); null = none yet
    pictures: null,    // the pictures choice beside the theme (ui/pictures.js cleanChoice): null = the theme's own
  };
}

/** Called once when a run reaches an ending. Pure on the two objects. */
export function recordEnding(life, s, id) {
  if (!id) return life;
  life.runs += 1;
  life.endings[id] = (life.endings[id] || 0) + 1;
  noteSeen(life, s);
  life.routes = [{ route: Object.values(s.picks), ending: id, ms: Math.round(s.clock) }, ...life.routes].slice(0, 20);
  if (!life.bestMs || s.clock < life.bestMs) life.bestMs = Math.round(s.clock);
  if (id === 'o_out') life.adcard = cardSnapshot(s, life);
  syncLife(life, life.runs);   // ending stickers go in the book under the run that just ended
  return life;
}

export function noteSeen(life, s) {
  for (const id of s.order) life.seen[id] = 1;
  return life;
}

export function serialize(run, life, extras = {}) {
  return JSON.stringify({ v: SAVE_VERSION, run, life, extras });
}

/* SLEEP (owner 2026-11-22, CONTRACT.md 6.4): small never deletes. A run saved with a Renewal stamp plays in small at
 * Depth 0 (no stamp, pace without the stamp's pay), and writes the stamp and the saved pace back as they were. Cut rows
 * stay in owned and order and sleep there (sim/economy.js has). The life's Renewal state is parsed as always and kept.
 * The toJSON below means a JSON clone of a sleeping run (JSON.parse(JSON.stringify(run))) wakes the stamp: never clone a
 * run that way. */
function sleepStamp(s, stamp, savedPace) {
  const pay = stamp.pay > 0 ? stamp.pay : 1;
  const playing = savedPace / pay;
  s.pace = playing;
  Object.defineProperty(s, 'toJSON', {
    configurable: true, enumerable: false,
    value() { return { ...this, pace: this.pace === playing ? savedPace : this.pace * pay, prestige: stamp }; },
  });
  Object.defineProperty(s, 'sleepingStamp', { configurable: true, enumerable: false, value: stamp });
}

/* EDITIONS, the two save rules of the small edition (lane S4). `saved` is what load/parse answered, `ed` the reading. */
const smallEd = (ed) => ed?.edition === 'small';
/** THE rule for an open Renewal Sky visit (a renewal applied, no run yet) loaded in small: no Sky, the plain ended card
 *  with New run on the player's own press, and `extras.sky` written back untouched (owner 2026-11-22). */
export const sleepingSky = (saved, ed) => smallEd(ed) && !!saved && !saved.run && !!saved.extras?.sky && typeof saved.extras.sky === 'object';
/** True when this save holds something the small edition keeps asleep: a cut row the run owns (or a card or ending of
 *  a fate set small keeps locked), a Renewal stamp on the
 *  run, Renewal state in the life, or an open Sky visit. The save-sleep card says so once (extras.sleepSeen). */
export function sleepsSomething(saved, ed) {
  if (!smallEd(ed) || !saved) return false;
  const run = saved.run, p = saved.life?.prestige;
  if (run && (run.sleepingStamp || Object.keys(run.owned || {}).some((id) => sleepsHere(id, ed)))) return true;
  if (p && (p.depth > 0 || p.dust > 0 || p.spent > 0 || p.core || Object.keys(p.own || {}).length || Object.keys(p.lit || {}).length
    || Object.keys(p.later?.own || {}).length)) return true;
  return sleepingSky(saved, ed);
}
/** The save-sleep card shows once per save: remembered in the save's own extras, never in a second storage key. */
export const saveSleepDue = (saved, ed, extras = saved?.extras) => sleepsSomething(saved, ed) && !extras?.sleepSeen;

function parseRun(src, ed) {
  if (!src || typeof src !== 'object') return null;
  const stamp = parseStamp(src.prestige);
  const s = createRun({ seed: num(src.seed, 0, 2 ** 32), mood: MOODS[src.mood] ? src.mood : null, ed, later: !!src.later || !!src.mood });
  /* pace already carries the run's prestige pay multiplier, so it is read back as saved, not multiplied again. */
  s.pace = num(src.pace, 1, CONFIG.MAX_PACE * (stamp?.pay || 1));
  if (stamp && runEdition(s)) sleepStamp(s, stamp, s.pace);
  else if (stamp) s.prestige = stamp;
  s.clock = num(src.clock);
  s.fuzz = num(src.fuzz);
  s.total = Math.max(s.fuzz, num(src.total));
  s.taps = num(src.taps);
  s.walls = num(src.walls);
  s.buys = num(src.buys);
  s.owned = { start: 1 };
  for (const [id, n] of Object.entries(obj(src.owned))) {
    const it = BY_ID[id];
    if (!it || it.group !== 'run') continue;
    const c = Math.floor(num(n, 0, it.grow ? it.grow.max : 1));
    if (c > 0) s.owned[id] = c;
  }
  const order = Array.isArray(src.order) ? src.order.filter((id) => typeof id === 'string' && s.owned[id]) : [];
  s.order = [...new Set(['start', ...order, ...Object.keys(s.owned)])];
  // Old runs could buy Questions before EMI. Mount its host first even if EMI was bought later.
  if (s.owned.quiz && (!s.owned.em_head || s.order.indexOf('em_head') > s.order.indexOf('quiz'))) {
    s.owned.em_head = 1;
    s.order = s.order.filter(id => id !== 'em_head');
    s.order.splice(s.order.indexOf('quiz'), 0, 'em_head');
  }
  for (const [f, lane] of Object.entries(obj(src.picks))) if (FORKS[f]?.opts[lane] && s.owned[f]) s.picks[f] = lane;
  for (const [k, v] of Object.entries(obj(src.sources))) s.sources[k] = num(v);
  for (const [k, v] of Object.entries(obj(src.spent))) s.spent[k] = num(v);
  const side = obj(src.side);
  s.side = { budget: num(side.budget), asked: num(side.asked), paid: num(side.paid) };
  for (const [id, t] of Object.entries(obj(src.toys))) {
    if (!Object.hasOwn(CONFIG.TOY_SHARE, id)) continue;
    const p = obj(t);
    s.toys[id] = { budget: num(p.budget), asked: num(p.asked), paid: num(p.paid) };
  }
  /* Recent income (sim/economy.js recentIncome): one 10 s bucket per slot. An old save has none and starts empty. */
  const inc = obj(src.inc), slots = Math.max(1, Math.round(CONFIG.TOY_CAP_S / 10));
  s.inc = { k: Math.floor(num(inc.k)), b: Array.isArray(inc.b) ? inc.b.slice(0, slots).map((v) => num(v)) : [], sum: 0 };
  s.inc.sum = s.inc.b.reduce((a, v) => a + v, 0);
  s.store = stores(src.store);
  s.off = cleanOff(src.off, s.owned);
  s.endless = !!src.endless && !!s.owned.onemore;
  s.ended = src.ended && s.owned[src.ended.id] && BY_ID[src.ended.id]?.kind === 'end' ? { id: src.ended.id, at: num(src.ended.at) } : null;
  recalc(s);
  if (s.store.journey) setupJourney(s);
  return s;
}

function parseLife(src) {
  const life = createLife();
  if (!src || typeof src !== 'object') return life;
  life.age = !!src.age;
  life.contract = !!src.contract;
  life.updates = Math.floor(num(src.updates));
  life.llamas = Math.floor(num(src.llamas ?? 3, 3, 12));
  life.runs = Math.floor(num(src.runs));
  for (const [id, n] of Object.entries(obj(src.endings))) if (ENDING_IDS.includes(id)) life.endings[id] = Math.floor(num(n, 0, 1e6));
  for (const id of Object.keys(obj(src.seen))) if (BY_ID[id]) life.seen[id] = 1;
  if (Array.isArray(src.routes)) {
    life.routes = src.routes.slice(0, 20).filter((r) => r && typeof r === 'object').map((r) => ({
      route: Array.isArray(r.route) ? r.route.filter((x) => typeof x === 'string').slice(0, 5) : [],
      ending: String(r.ending),
      ms: num(r.ms),
    }));
  }
  life.bestMs = num(src.bestMs);
  life.perk = BY_ID[src.perk]?.lane === 'look' ? src.perk : null;
  life.store = stores(src.store);
  life.prestige = parsePrestige(src.prestige);
  life.stickers = parseStickers(src.stickers);
  life.tally = parseLifeTally(src.tally);
  restoreSeason(life);   // the Christmas stickers and counters an older game dropped come back from life.store (all year)
  life.adcard = parseCardSnapshot(src.adcard);
  life.notesRead = cleanVersion(src.notesRead);   // a save from before the notepad has none: it reads as returning
  life.pictures = cleanChoice(src.pictures);   // checked again against the host's catalog when the game starts
  return life;
}

/** Returns {run, life, extras} or null when the string is not a save we can read. run can be null on its own.
 *  ed: the edition reading the run plays under (ui/edition.js); none = the whole game. */
export function parse(raw, { ed = null } = {}) {
  if (typeof raw !== 'string' || raw.length > 400_000) return null;
  let data;
  try { data = JSON.parse(raw); } catch { return null; }
  if (!data || data.v !== SAVE_VERSION) return null;
  return { run: parseRun(data.run, ed), life: parseLife(data.life), extras: obj(data.extras) };
}

/** Browser storage helpers: every call swallows the quota and privacy errors. */
export function load(storage, opts) {
  try { const raw = storage?.getItem(SAVE_KEY); return raw ? parse(raw, opts) : null; } catch { return null; }
}

export function store(storage, run, life, extras) {
  try { storage?.setItem(SAVE_KEY, serialize(run, life, extras)); return true; } catch { return false; }
}

// A tab left at the menu may predate another tab's run. Patch only the requested
// field on the latest raw save. Do not normalize its run or recreate a removed save.
export function patchMenuSave(storage, section, key, value) {
  try {
    const raw = storage.getItem(SAVE_KEY);
    if (!raw || raw.length > 400_000) return false;
    const data = JSON.parse(raw);
    if (data?.v !== SAVE_VERSION || !['extras', 'life'].includes(section)) return false;
    if (section === 'extras' && data.extras == null) data.extras = {};
    const target = data[section];
    if (!target || typeof target !== 'object' || Array.isArray(target)) return false;
    target[key] = value;
    const next = JSON.stringify(data);
    if (next.length > 400_000) return false;
    storage.setItem(SAVE_KEY, next);
    return true;
  } catch { return false; }
}

export function forget(storage) {
  try { storage?.removeItem(SAVE_KEY); return true; } catch { return false; }
}
