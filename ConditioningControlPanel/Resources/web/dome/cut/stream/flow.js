/* ============================================================================
 * dome/cut/stream/flow.js - the stream lane's pure rules (no three.js, no DOM):
 * what the address asks for (?v= and ?len=), which lengths the picker offers,
 * what cap a pick plays to, how three cards are rolled from the pool, the
 * remembered length, and the time labels on the cards. Node tests import it
 * bare (tests/stream-flow.test.mjs).
 * ==========================================================================*/

import { LENGTHS, MODES, DIFFICULTIES } from '../core/contract.js';

export const LEN_KEY = 'dome.cut.len';
export const DEFAULT_LEN = 300;
export const CARDS = 3;
const LEN_WORDS = new Map([[300, '5 min'], [600, '10 min'], [1200, '20 min'], [null, 'full']]);

/** A length choice as the address and the store write it: '300' | '600' | '1200' | 'full'. */
export const lenToken = (len) => (len == null ? 'full' : String(len));
/** '300' | '600' | '1200' | 'full' (and 5 / 10 / 20 as minutes) -> a LENGTHS value; undefined when unreadable. */
export function readLen(raw) {
  if (raw == null) return undefined;
  const s = String(raw).trim().toLowerCase();
  if (s === 'full' || s === 'all' || s === '0') return null;
  const n = parseInt(s, 10);
  if (LENGTHS.includes(n)) return n;
  if (LENGTHS.includes(n * 60)) return n * 60;
  return undefined;
}
export const lenLabel = (len) => LEN_WORDS.get(len === undefined ? null : len) || 'full';

/** The address: ?v=<page address or id>&len=<300|600|1200|full>. { v, len } (len undefined when not given). */
export function readAsk(search) {
  let q;
  try { q = new URLSearchParams(search || ''); } catch (e) { q = new URLSearchParams(); }
  const v = (q.get('v') || '').trim();
  return { v: v || null, len: readLen(q.get('len')), debug: q.get('streamdebug') === '1' };
}

/** The cap a pick plays to: the chosen length when the video is longer, else null (the whole video). */
export function capFor(len, duration) {
  if (len == null) return null;
  if (!(duration > 0)) return len;
  return duration > len + 5 ? len : null;   // a video a few seconds over a length plays whole
}

/** The lengths the row offers for the cards shown: a length only when at least one of them is longer, and always full. */
export function lengthsOffered(durations) {
  const longest = Math.max(0, ...(durations || []).map((d) => (d > 0 ? d : Infinity)));
  return LENGTHS.filter((len) => len == null || longest > len + 5);
}

/** The length in force: the remembered one when offered, else the first default (5 min, or full for short videos). */
export function lengthInForce(remembered, offered) {
  if (remembered !== undefined && offered.includes(remembered)) return remembered;
  return offered.includes(DEFAULT_LEN) ? DEFAULT_LEN : null;
}

/** Read and write the remembered length; storage is anything with getItem / setItem, or null. */
export function recallLen(storage) {
  try { return storage ? readLen(storage.getItem(LEN_KEY)) : undefined; } catch (e) { return undefined; }
}
export function storeLen(storage, len) {
  try { if (storage) storage.setItem(LEN_KEY, lenToken(len)); } catch (e) { /* private mode: not remembered */ }
}

/** Videos worth a level: a beat the scan heard (mark strong or some) or hand-picked. */
export const playable = (v) => !!v && (v.picked || v.mark === 'strong' || v.mark === 'some');

/**
 * Roll CARDS distinct videos from the pool: only playable ones, the hand-picked weighted double, the strong beats
 * one and a half, and none of the last roll's ids while enough others remain. rng() is 0..1.
 */
export function rollCards(pool, lastIds = [], rng = Math.random, n = CARDS, keep = playable) {
  const list = (pool || []).filter(keep);
  const fresh = list.filter((v) => !lastIds.includes(v.id));
  const from = fresh.length >= n ? fresh : list;
  const bag = from.map((v) => ({ v, w: (v.picked ? 2 : 1) * (v.mark === 'strong' ? 1.5 : 1) }));
  const out = [];
  while (out.length < n && bag.length) {
    let total = 0;
    for (const b of bag) total += b.w;
    let r = rng() * total, k = 0;
    for (; k < bag.length - 1; k++) { r -= bag[k].w; if (r < 0) break; }
    out.push(bag[k].v);
    bag.splice(k, 1);
  }
  return out;
}

// ---- round 14 (lane POOL-A): levels made from the beat of a pool video, which have no Deeper show ----------------

/** The words a level with no Deeper show adds (the owner reads them before they stay). */
export const POOL_WORDS = Object.freeze({
  line: 'level from the beat',               // a card's small line, in place of 'track by <author>'
  over: 'over the level from the beat',      // record mode, recording over such a level
  noShow: 'no Deeper show',                  // the house's session card, after the length
});

/**
 * Whether a level has a Deeper show, from its /__cut/tracks.json row or a card's track: the row's own `show` when the
 * server says so (true or false), else a row that names its author is a catalogue track (every catalogue track level
 * names one) and a row with none is a level made from the beat of a pool video (pool-to-level.mjs writes no author).
 */
export function hasShow(t) {
  if (!t || typeof t !== 'object') return false;
  if (typeof t.show === 'boolean') return t.show;
  return typeof t.author === 'string' && !!t.author.trim();
}
/** A card's track (trackCards and cardsFor write its show): only show false is a level with no Deeper show. */
export const cardShow = (track) => !!track && typeof track === 'object' && track.show !== false;
/** How many of the levels have a Deeper show (what lights the deeper pill). */
export const showCount = (tracks) => (Array.isArray(tracks) ? tracks.filter(hasShow).length : 0);
/**
 * The mode a run of card v plays in: the mode in force, except that a deeper pick of a video with no Deeper show plays
 * it plain ('watch', the house's plain session).
 */
export function runModeFor(mode, v) {
  if (mode !== 'deeper') return mode;
  return v && cardShow(v.track) ? 'deeper' : 'watch';
}

/**
 * Round 6 (lane TRACKS): the picker's cards in play mode when levels made from catalogue tracks exist
 * (/__cut/tracks.json: [{ id, title, length, author }]). Each card is { id, title, pageUrl, duration, mark, bpm,
 * picked: false, track: { author, title } }: the video's own title and address from the pool when it is there, else
 * the track's title and the bare id. With more than n, n are rolled (none of the last roll while enough others remain).
 */
export function trackCards(tracks, pool = [], lastIds = [], rng = Math.random, n = CARDS) {
  const byId = new Map((pool || []).filter(Boolean).map((v) => [String(v.id), v]));
  const list = (tracks || []).filter((t) => t && /^\d{1,9}$/.test(String(t.id))).map((t) => {
    const v = byId.get(String(t.id)) || null;
    const len = Number.isFinite(t.length) && t.length > 0 ? t.length : v && v.duration > 0 ? v.duration : null;
    return { id: String(t.id), title: (v && v.title) || t.title || String(t.id), pageUrl: (v && v.pageUrl) || String(t.id), duration: len,
      mark: v ? v.mark : null, bpm: v ? v.bpm : null, picked: false, track: { author: typeof t.author === 'string' && t.author ? t.author : null, title: t.title || null, show: hasShow(t) },
      take: takeOf(t.take) };
  });
  if (list.length <= n) return list;
  // round 8 (lane OVER): with more than n, the cards walk the levels shortest first (the owner: short videos first):
  // the first n, then each "roll again" the n after the last shown, round again at the end (rng is no longer used)
  list.sort((a, b) => (a.duration || Infinity) - (b.duration || Infinity) || Number(a.id) - Number(b.id));
  const lastId = Array.isArray(lastIds) && lastIds.length ? String(lastIds[lastIds.length - 1]) : null;
  const at = lastId == null ? -1 : list.findIndex((v) => v.id === lastId);
  const from = at + 1;
  const out = [];
  for (let k = 0; k < n; k++) out.push(list[(from + k) % list.length]);
  return out;
}
/** Whether "roll again" has anything else to roll: the pool with no track levels, the track levels when more than fit. */
export const canRoll = (tracks, n = CARDS) => !tracks || !tracks.length || tracks.length > n;

/**
 * Round 8 (lane OVER): his newest hand level on a video, as /__cut/tracks.json lists it ({ n, over }: its take number,
 * and whether it was recorded over the catalogue level and merged into it), checked; null with none.
 */
export function takeOf(raw) {
  if (!raw || typeof raw !== 'object') return null;
  const n = Number(raw.n);
  return Number.isInteger(n) && n > 0 && n < 1e6 ? { n, over: !!raw.over } : null;
}

/**
 * The small line under a track card's length. mode 'play' (the default): 'track by <author>' (or 'catalogue track'
 * with no name), and round 8 with his take on the video 'track by <author> + your take <n>' (a take recorded over the
 * level) or 'your take <n>' (a blank one). In record mode it says what a press records: 'over the track by <author>'
 * (mode 'over') or 'a blank take' (mode 'blank', and any card with no catalogue level).
 */
export function trackLine(v, mode = 'play') {
  if (!v) return '';
  // round 14 (lane POOL-A): a level made from the beat of a pool video names no track (it has none)
  const pool = !!v.track && !cardShow(v.track);
  const by = v.track ? (pool ? POOL_WORDS.line : v.track.author ? `track by ${v.track.author}` : 'catalogue track') : '';
  if (mode === 'over') return v.track ? (pool ? POOL_WORDS.over : `over the ${by}`) : 'a blank take';
  if (mode === 'blank') return 'a blank take';
  if (!v.track) return '';
  const t = takeOf(v.take);
  if (!t) return by;
  return t.over ? `${by} + your take ${t.n}` : `your take ${t.n}`;
}

/**
 * Round 8 (lane OVER): the level a card starts, as the knob the sync lane reads at the track: 'hand' (his newest take
 * on the video, merged or blank: his is the newest word), 'track' (its catalogue level) or null (the analysed level).
 * In record mode: 'track' when recording over the level and the video has one (the catalogue level, never his last
 * merge), else null (a blank take).
 */
export function levelKnobFor(v, { recording = false, over = false, mode = 'play' } = {}) {
  if (!v) return null;
  if (recording) return over && v.track ? 'track' : null;
  if (mode === 'deeper') return v.track ? 'track' : null;   // round 9 (lane HOUSE): the performance is the catalogue track's, never his take
  if (takeOf(v.take)) return 'hand';
  return v.track ? 'track' : null;
}

/** Round 8 (lane OVER): set the knobs of levelKnobFor on the page's shared params (hand=1, level=track, or neither). */
export function setLevelKnob(params, knob) {
  if (!params || typeof params.set !== 'function') return;
  if (knob === 'hand') params.set('hand', '1'); else params.delete('hand');
  if (knob === 'track') params.set('level', 'track');
  else if (params.get('level') === 'track') params.delete('level');
}

/**
 * Round 8 (lane OVER): the address of the record switch and of the picker's over pill. record: the mode wanted;
 * over: in record mode, over the level (the default) or blank. The level knobs go (the picker sets them per card).
 */
export function modeSearch(search, { record, over = true }) {
  const q = new URLSearchParams(search || '');
  q.delete('hand');
  if (q.get('level') === 'track') q.delete('level');
  if (record) { q.set('record', '1'); if (over) q.set('over', '1'); else q.delete('over'); }
  else { q.delete('record'); q.delete('over'); }
  return '?' + q.toString();
}

/** 135 -> '2:15', 3905 -> '1:05:05', unknown -> ''. */
export function clockLabel(s) {
  if (!(s >= 0) || !Number.isFinite(s)) return '';
  const t = Math.round(s), h = Math.floor(t / 3600), m = Math.floor((t % 3600) / 60), sec = t % 60;
  const two = (x) => String(x).padStart(2, '0');
  return h ? `${h}:${two(m)}:${two(sec)}` : `${m}:${two(sec)}`;
}

/** The line under a card's title: its length, what it plays to with the length in force, and its beat. */
export function cardLine(v, len) {
  const cap = capFor(len, v.duration);
  const parts = [clockLabel(v.duration)];
  // round 14 (lane POOL-B): a card whose level is one stretch of a longer video (stream/stretch.js cardOf) names the
  // minutes of the video it plays, since "plays whole" would read as the whole video
  const part = v.part && Number.isFinite(v.part.startS) && Number.isFinite(v.part.endS) ? v.part : null;
  if (part) parts.push(cap == null ? `plays ${clockLabel(part.startS)} to ${clockLabel(part.endS)}` : `plays ${lenLabel(cap)} from ${clockLabel(part.startS)}`);
  else parts.push(cap == null ? 'plays whole' : `plays ${lenLabel(cap)}`);
  return parts.filter(Boolean).join('  ·  ');
}
export const beatWords = (mark) => (mark === 'strong' ? 'strong beat' : mark === 'some' ? 'some beat' : 'no clear beat');

/** The phase order the lane walks; 'done' goes back to 'loading' (again) or 'pick' (another). */
export const NEXT = Object.freeze({ pick: 'loading', loading: 'countdown', countdown: 'play', play: 'done' });

/** Round 6 (lane TUNE): whether the end of a video shows this lane's result card. Not while the owner records a take
 *  (cut.recording): the take lane's own card ("play it", "again") is the one he answers then. */
export const showsResult = (recording) => !recording;

// ---- round 9 (lane HOUSE): theater mode, the four pills ----------------------------------------------------------

export const MODE_KEY = 'dome.cut.mode';
/** The pills' order and their words, lower case as the other pills. Round 11 (the owner cut the bubbles mode): three
 *  pills; 'bubbles' stays one of the contract's MODES, so the address knob mode=bubbles still reaches it for probes. */
export const MODE_PILLS = Object.freeze(['play', 'watch', 'deeper']);
/** A mode as the address writes it (any of the contract's MODES), or undefined when unreadable. */
export function readMode(raw) {
  if (raw == null) return undefined;
  const s = String(raw).trim().toLowerCase();
  return MODES.includes(s) ? s : undefined;
}
/** The remembered pick: one of the pills; a remembered 'bubbles' (round 9) reads as 'watch'. */
export function recallMode(storage) {
  try {
    const m = storage ? readMode(storage.getItem(MODE_KEY)) : undefined;
    return m === 'bubbles' ? 'watch' : m;
  } catch (e) { return undefined; }
}
export function storeMode(storage, mode) {
  try { if (storage && MODE_PILLS.includes(mode)) storage.setItem(MODE_KEY, mode); } catch (e) { /* private mode: not remembered */ }
}
/** Whether a pill can be pressed: deeper only while catalogue levels exist (the server's tracks.json lists some). */
export const modeLit = (mode, trackCount) => mode !== 'deeper' || trackCount > 0;
/** The mode in force: the wanted one when its pill is lit, else play. */
export function modeInForce(wanted, trackCount) {
  const m = readMode(wanted) || 'play';
  return modeLit(m, trackCount) ? m : 'play';
}
/** The modes whose cards are the catalogue levels (while any exist); watch and bubbles may roll the whole pool. */
export const tracksOnly = (mode) => mode === 'play' || mode === 'deeper';
/** Anything with an id and an address is worth watching: no beat is needed when nothing is played against it. */
export const watchable = (v) => !!v && v.id != null && !!(v.pageUrl || v.id);

/**
 * The picker's cards for a mode. play and deeper: the catalogue levels while any exist (trackCards), else the pool
 * rolled as before. watch and bubbles: the whole pool rolled (any video, beat or not), each card that has a catalogue
 * level carrying its track (so its line credits it and its level, sections and tones, still loads).
 */
export function cardsFor(mode, tracks, pool, lastIds = [], rng = Math.random, n = CARDS) {
  const all = Array.isArray(tracks) ? tracks : [];
  // round 14 (lane POOL-A): deeper offers only the levels that have a Deeper show; play every level
  const list = mode === 'deeper' ? all.filter(hasShow) : all;
  if (tracksOnly(mode)) return list.length ? trackCards(list, pool, lastIds, rng, n) : rollCards(pool, lastIds, rng, n);
  const byId = new Map(list.filter((t) => t && /^\d{1,9}$/.test(String(t.id))).map((t) => [String(t.id), t]));
  return rollCards(pool, lastIds, rng, n, watchable).map((v) => {
    const t = byId.get(String(v.id));
    return t ? { ...v, track: { author: typeof t.author === 'string' && t.author ? t.author : null, title: t.title || null, show: hasShow(t) }, take: takeOf(t.take) } : v;
  });
}
// ---- lane PICKER (2026-12-10, the owner: "in the level picker I got no way to scroll or select other levels"): the
// house's pickers list EVERY level, a page of cards at a time, paged with the stick up or down or the arrows ---------

/** A page of the house's picker: three cards across, two rows. */
export const PAGE = Object.freeze({ cols: 3, rows: 2, size: 6 });
/** Every level as a card (cardsFor 'play' with no limit), shortest first and then by id, as the roll walked them. */
export function allLevels(tracks, pool, rng = Math.random) {
  const list = cardsFor('play', tracks, pool, [], rng, Infinity);
  return list.slice().sort((a, b) => (a.duration || Infinity) - (b.duration || Infinity) || Number(a.id) - Number(b.id));
}
/** How many pages n cards fill (at least one). */
export const pageCount = (n, size = PAGE.size) => Math.max(1, Math.ceil((Number(n) || 0) / size));
/** A page number kept inside 0 .. pages - 1 (no wrap: the ends stop, as a list does). */
export function clampPage(page, n, size = PAGE.size) {
  const p = Math.floor(Number(page) || 0);
  return Math.max(0, Math.min(pageCount(n, size) - 1, p));
}
/** The cards on a page. */
export function pageOf(list, page, size = PAGE.size) {
  if (!Array.isArray(list)) return [];
  const p = clampPage(page, list.length, size);
  return list.slice(p * size, (p + 1) * size);
}
/** The page a card with this id is on, or -1. */
export function pageOfId(list, id, size = PAGE.size) {
  const i = Array.isArray(list) ? list.findIndex((v) => v && String(v.id) === String(id)) : -1;
  return i < 0 ? -1 : Math.floor(i / size);
}
/** The line beside the pills: 'page 2 of 8' (page counted from 0). */
export const pageLine = (page, pages) => `page ${page + 1} of ${pages}`;
/** A stick push as a page step: down shows the next page, up the one before; anything else is no step. */
export const stickStep = (dir) => (dir === 'down' ? 1 : dir === 'up' ? -1 : 0);

/** Whether "roll again" has anything else to roll in a mode. */
export const canRollIn = (mode, tracks, n = CARDS) => (tracksOnly(mode) ? canRoll(mode === 'deeper' && Array.isArray(tracks) ? tracks.filter(hasShow) : tracks, n) : true);

// ---- round 10 (lane LEVELS): the difficulty, three pills shown when the mode is play ---------------------------------

export const DIFF_KEY = 'dome.cut.diff';
/** The pills' order and their words (the contract's DIFFICULTIES). */
export const DIFF_PILLS = DIFFICULTIES;
/** A difficulty as the address or the store writes it, or undefined when unreadable. */
export function readDiff(raw) {
  if (raw == null) return undefined;
  const s = String(raw).trim().toLowerCase();
  return DIFFICULTIES.includes(s) ? s : undefined;
}
export function recallDiff(storage) {
  try { return storage ? readDiff(storage.getItem(DIFF_KEY)) : undefined; } catch (e) { return undefined; }
}
export function storeDiff(storage, d) {
  try { if (storage && readDiff(d)) storage.setItem(DIFF_KEY, d); } catch (e) { /* private mode: not remembered */ }
}
/** Whether the difficulty row shows: in mode play only, and never in record mode (a take is always easy). */
export const diffShown = (mode, recording = false) => mode === 'play' && !recording;
/** The difficulty a run starts on: the pick in play, always easy while recording (the contract's rule for a take). */
export const diffForRun = (diff, recording = false) => (recording ? 'easy' : readDiff(diff) || 'easy');

/** The grip hold that leaves a theater run (the gesture record mode has): step(dt, left, right) is true once, the frame
 *  both grips have been held holdS. Pure. */
export const LEAVE_HOLD_S = 1;
export function createGripHold(holdS = LEAVE_HOLD_S) {
  let held = 0, fired = false;
  return {
    step(dt, left, right) {
      if (!(left && right)) { held = 0; fired = false; return false; }
      held += Math.max(0, Number(dt) || 0);
      if (!fired && held >= holdS) { fired = true; return true; }
      return false;
    },
    get held() { return held; },
  };
}
