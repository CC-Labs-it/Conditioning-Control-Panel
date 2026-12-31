/* ============================================================================
 * dome/cut/take/level.js - from the owner's take to a hand-made level (lane
 * TAKE, round 5). Pure: no three.js, no DOM, so node tests import it bare and
 * the kit's analyze/take/take-to-level.mjs runs it on this PC.
 *
 * The owner: "have me actually play a level, pressing the buttons when i think
 * there should be a bubble or something to pop, then we can map out the level
 * and the words". A take (`cut-take/1`, what the record page posts) is his
 * presses with the clock's time; a hand level (`cut-hand/1`, what the page
 * loads under hand=1) is those presses made into targets:
 *
 *   1. THE OFFSET. Each press carries his reaction and the sound's way to his
 *      ear, so it lands a little after the beat he meant. The constant part is
 *      read from the take itself: every press against the beat before it (a
 *      press up to TAKE.earlyS ahead of a beat counts as early for that beat),
 *      the median of those, then the median of what is left against the
 *      nearest beat or listed onset (kick, snare, hat) within TAKE.snapS, and
 *      the sum is taken off every press.
 *   2. THE SNAP. Each press then moves onto the nearest onset or beat within
 *      TAKE.snapS and stays where it was otherwise; the raw time is kept beside.
 *      Nearest is weighted (TAKE.weight): the hats come every sixteenth, so a
 *      beat or a kick pulls from a little farther than a hat beside it.
 *   3. THE MERGE. Two presses of one kind nearer than a sixteenth note are one
 *      (the second is a bounce of the first); different kinds are never merged,
 *      so both triggers at once are two targets.
 *   4. THE TARGETS. A press is the moment its target should be SHOT, so it is
 *      the entry's popAt and at = popAt - PLAY.leadS. The button says the kind
 *      (BUTTONS, the director's pick): a bubble takes the next of the four
 *      kinds from a shuffled bag (each comes round, never the same twice
 *      running), a card is a lone card, a word is a word. Where the hand aimed
 *      inside the seated window (PLAY.spawnAzDeg, spawnElDeg) becomes the
 *      entry's aim; elsewhere a bubble or a card takes the next place of the
 *      even spread over the video's face, as the generated plan does (round
 *      6), and a word the side by turns as before.
 *   5. THE WORDS. A word press takes the heard word nearest in time (the
 *      words file of the video, within TAKE.wordNearS, a sure one first, a word
 *      said just before the press ahead of one said after it, never the same
 *      said word twice); with none near it takes the next of the
 *      video's own trigger words (the heard words that are in the pool, in the
 *      order the video says them), else the next of the pool.
 *
 * Nothing about the owner is written: times, kinds, buttons, places and words.
 * ==========================================================================*/

import { PLAY, makeGrid, beatAt } from '../core/contract.js';
import { beatsOf, landings, travelEnd, edgeOf, hitsOnBeats, KINDS, seeded, seedOf, SNARE_NEAR_S, spreadPlace, FACE_DEFAULT } from '../sync/plan.js';
import { heardCandidates, cleanPool } from '../words/plan.js';

export const TAKE_FORMAT = 'cut-take/1';
export const HAND_FORMAT = 'cut-hand/1';
export const TAKE = Object.freeze({
  earlyS: 0.15,        // a press this far ahead of a beat is early for it, not late for the one before
  snapS: 0.12,         // a press moves onto an onset or a beat this near, and stays put otherwise
  mergeBeats: 0.25,    // two presses of one kind nearer than this many beats (a sixteenth) are one
  wordNearS: 1.5,      // a word press takes a heard word this near in time
  laterWord: 2,        // a word said after the press counts this many times as far as one said before it
  maxTaps: 4000,       // a take holds at most this many presses
  // how near a press must be to snap, by what it snaps to: the hats come every sixteenth, so a press a hair off its
  // beat would land on a hat beside it; a beat counts as this share of its distance, a kick, a snare, a hat as these
  weight: Object.freeze({ beat: 0.6, kick: 0.7, snare: 0.8, hat: 1 }),
  azSpread: [10, 28],  // a target with no aim of his: this far to one side, sides by turns
  elSpread: [4, 18],
});

/**
 * The director's pick of buttons (he may change it later, since every press records its button): the right trigger
 * a bubble, the left trigger a big picture card, a face button (A, B, X, Y) a word; on the flat page a left click a
 * bubble, a right click a card, the space bar a word.
 */
export const BUTTONS = Object.freeze({
  trigger: Object.freeze({ right: 'bubble', left: 'card' }),
  a: 'word', b: 'word', x: 'word', y: 'word',
  click: 'bubble', rightclick: 'card', space: 'word',
});
export const TAP_KINDS = Object.freeze(['bubble', 'card', 'word']);

const isNum = (v) => typeof v === 'number' && Number.isFinite(v);
const round = (v, d = 4) => { const m = 10 ** d; return Math.round(v * m) / m; };
const clamp = (v, a, b) => (v < a ? a : v > b ? b : v);

/** The kind a press makes: 'bubble' | 'card' | 'word', or null for a button nobody mapped. */
export function kindOf(tap, map = BUTTONS) {
  if (!tap) return null;
  // round 6 (lane TRACKS): a press made from a catalogue track has no button and says its kind itself
  if (tap.button == null && TAP_KINDS.includes(tap.kind)) return tap.kind;
  const m = map[tap.button];
  if (m == null) return null;
  if (typeof m === 'string') return m;
  return m[tap.hand] || null;
}

/** Whether an aim (degrees about straight ahead) is inside the seated window, where a target may appear. */
export function inWindow(az, el) {
  return isNum(az) && isNum(el) && Math.abs(az) <= PLAY.spawnAzDeg && el >= PLAY.spawnElDeg[0] && el <= PLAY.spawnElDeg[1];
}

function median(list) {
  if (!list.length) return 0;
  const s = list.slice().sort((a, b) => a - b);
  const m = s.length >> 1;
  return s.length % 2 ? s[m] : (s[m - 1] + s[m]) / 2;
}

/**
 * Every time a press may snap to, sorted: [{ t, band }] with band 'kick' | 'snare' | 'hat' (the level's listed
 * onsets) or 'beat' (the grid's beats up to `until`).
 */
export function snapTargets(level, grid, until) {
  const out = [];
  const on = level && level.onsets;
  if (on) {
    for (const band of ['kick', 'snare', 'hat']) {
      const list = Array.isArray(on[band]) ? on[band] : [];
      for (const p of list) { const t = Array.isArray(p) ? Number(p[0]) : Number(p && p.t); if (Number.isFinite(t)) out.push({ t, band }); }
    }
  }
  for (const t of beatsOf(grid, until)) out.push({ t, band: 'beat' });
  return out.sort((a, b) => a.t - b.t);
}

/**
 * The target a press at t snaps to: the one nearest by its weighted distance (TAKE.weight: a beat or a kick pulls
 * from farther than a hat), among those within TAKE.snapS. { t, band, d } (d the plain distance), or null with none.
 */
export function nearestTarget(targets, t) {
  if (!targets.length) return null;
  let lo = 0, hi = targets.length;
  while (lo < hi) { const m = (lo + hi) >> 1; if (targets[m].t < t - TAKE.snapS) lo = m + 1; else hi = m; }
  let best = null, bw = Infinity;
  for (let i = lo; i < targets.length && targets[i].t <= t + TAKE.snapS; i++) {
    const d = Math.abs(targets[i].t - t);
    const w = d * (TAKE.weight[targets[i].band] || 1);
    // a beat wins a tie with an onset on it (it is the judge's own moment)
    if (w < bw - 1e-9 || (Math.abs(w - bw) <= 1e-9 && targets[i].band === 'beat')) { bw = w; best = { t: targets[i].t, band: targets[i].band, d }; }
  }
  return best;
}

/**
 * The constant offset of a take, in seconds (positive: he pressed late): the median of each press against the beat
 * before it (a press within TAKE.earlyS ahead of a beat counts as early for that beat), refined by the median of
 * what is left against the nearest beat or onset within TAKE.snapS. times: the presses' raw times.
 */
export function estimateOffset(times, grid, targets = null) {
  const list = (times || []).filter(isNum);
  if (!list.length || !grid) return 0;
  const step = 60 / (grid.bpm || 100);
  const d = list.map((t) => {
    const b = beatAt(grid, t);
    const prev = b.prev, next = b.next;
    if (prev == null) return next == null ? 0 : t - next;
    const span = next == null ? step : next - prev;
    let e = t - prev;
    if (e >= span - TAKE.earlyS) e -= span;
    return e;
  });
  const coarse = median(d);
  const tg = targets || snapTargets(null, grid, Math.max(...list) + 2);
  const rest = [];
  for (const t of list) { const n = nearestTarget(tg, t - coarse); if (n && n.d <= TAKE.snapS) rest.push(t - coarse - n.t); }
  return rest.length >= 3 ? coarse + median(rest) : coarse;
}

/** A take's presses made ready: { t (snapped), raw, corrected, snap (band or null), kind, hand, button, az, el }, sorted. */
export function snapTaps(taps, offset, targets) {
  const out = [];
  for (const p of taps) {
    const kind = kindOf(p);
    if (!kind || !isNum(p.t)) continue;
    const c = p.t - offset;
    const n = nearestTarget(targets, c);
    const snapped = n && n.d <= TAKE.snapS;
    out.push({ t: snapped ? n.t : c, raw: p.t, corrected: c, snap: snapped ? n.band : null, kind, hand: p.hand || null, button: p.button,
      az: isNum(p.az) ? p.az : null, el: isNum(p.el) ? p.el : null, merged: 0,
      text: typeof p.text === 'string' && p.text.trim() ? p.text.trim() : null, bubble: KINDS.includes(p.bubble) ? p.bubble : null });
  }
  return out.sort((a, b) => a.t - b.t || a.raw - b.raw);
}

/** Presses of one kind nearer than a sixteenth note (beatS * TAKE.mergeBeats) are one: the first stays, counting the rest. */
export function mergeTaps(taps, beatS) {
  const gap = beatS * TAKE.mergeBeats - 1e-6;
  const last = new Map();
  const out = [];
  for (const p of taps) {
    const l = last.get(p.kind);
    if (l && p.t - l.t < gap) { l.merged++; continue; }
    out.push(p);
    last.set(p.kind, p);
  }
  return out;
}

/** The bubbles' kinds in turn: a seeded shuffled bag of the four, each comes round, never the same twice running. */
export function kindTurns(seed) {
  const rnd = seeded(seed >>> 0);
  let bag = [], last = null;
  return () => {
    if (!bag.length) {
      bag = KINDS.slice();
      for (let i = bag.length - 1; i > 0; i--) { const j = Math.floor(rnd() * (i + 1)); const x = bag[i]; bag[i] = bag[j]; bag[j] = x; }
      if (bag[0] === last && bag.length > 1) { const x = bag[0]; bag[0] = bag[1]; bag[1] = x; }
    }
    last = bag.shift();
    return last;
  };
}

/**
 * The words a word press can take, from the words file's heard list: { sure, all, triggers }. sure and all are
 * candidates { text, t, end, strong } (sure: the words worth betting on; all: every word, sure or not, that would
 * fly); triggers the distinct texts of the pool the video says, in the order it first says them.
 */
export function wordChoices(heard, pool) {
  const sure = heardCandidates(heard, pool);
  const loose = heardCandidates((Array.isArray(heard) ? heard : []).map((h) => (h && typeof h === 'object' ? { ...h, sure: true } : h)), pool);
  const triggers = [];
  for (const c of sure) if (c.strong && !triggers.includes(c.text)) triggers.push(c.text);
  return { sure, all: loose, triggers };
}

/** The heard word for a press at t: the nearest sure one within TAKE.wordNearS, else the nearest of any; null with none. */
export function nearestWord(choices, t, used) {
  // a press answers what he just heard, so a word said after it counts TAKE.laterWord times as far
  const gapOf = (c) => (t < c.t ? (c.t - t) * TAKE.laterWord : t > c.end ? t - c.end : 0);
  for (const list of [choices.sure, choices.all]) {
    let best = null, bd = Infinity;
    for (const c of list) {
      const key = c.t + '|' + c.text;
      if (used.has(key)) continue;
      const d = gapOf(c);
      if (d <= TAKE.wordNearS && d < bd) { bd = d; best = c; }
    }
    if (best) { used.add(best.t + '|' + best.text); return best; }
  }
  return null;
}

/**
 * The hand level from a take. take: `cut-take/1` { video, length, taps: [{ t, hand, button, az, el }], grid: { bpm,
 * offset } }; level: the analysed level of the video (`cut-level/2`) or null; heard: its words file's heard list or
 * []; pool: the trigger words (CCP Default's when the page's preset is not known); n: the take's number. Returns
 * `cut-hand/1`: { format, id, take, offsetS, grid, plan, words, taps, counts }.
 */
export function takeToHand({ take, level = null, heard = [], pool = [], n = null, offsetS: fixedOffset = null } = {}) {
  if (!take || take.format !== TAKE_FORMAT) throw new Error('not a ' + TAKE_FORMAT + ' take');
  const id = String(take.video);
  const tg = take.grid && isNum(take.grid.bpm) && take.grid.bpm > 0 ? take.grid : null;
  const grid = makeGrid(level && level.grid ? level.grid : { bpm: tg ? tg.bpm : 100, offset: tg && isNum(tg.offset) ? tg.offset : 0, beatsPerBar: tg && tg.beatsPerBar ? tg.beatsPerBar : 4 });
  const per = grid.beatsPerBar || 4;
  const raw = (Array.isArray(take.taps) ? take.taps : []).slice(0, TAKE.maxTaps);
  const lastT = raw.reduce((m, p) => (isNum(p.t) && p.t > m ? p.t : m), 0);
  const duration = Math.max(level && isNum(level.duration) ? level.duration : 0, isNum(take.length) ? take.length : 0, lastT + 4);
  const beats = beatsOf(grid, duration + 8);
  const beatS = beats.length > 1 ? (beats[beats.length - 1] - beats[0]) / (beats.length - 1) : 60 / (grid.bpm || 100);
  const targets = snapTargets(level, grid, duration + 8);
  // round 6 (lane TRACKS): a fixed offset (0 for a catalogue track, placed on a timeline, not by reflex) skips the estimate
  const offsetS = isNum(fixedOffset) ? fixedOffset : estimateOffset(raw.filter((p) => kindOf(p)).map((p) => p.t), grid, targets);
  const snapped = snapTaps(raw, offsetS, targets);
  const taps = mergeTaps(snapped, beatS);
  const snares = level && level.onsets && Array.isArray(level.onsets.snare) && level.onsets.snare.length ? hitsOnBeats(beats, level.onsets.snare, SNARE_NEAR_S) : null;

  const nextKind = kindTurns(seedOf('take:' + id + ':' + (n == null ? '' : n)));
  const rnd = seeded(seedOf('place:' + id + ':' + (n == null ? '' : n)));
  let side = rnd() < 0.5 ? -1 : 1;
  const place = (p) => {
    if (inWindow(p.az, p.el)) return { az: round(p.az, 1), el: round(p.el, 1), aim: true };
    side = -side;
    const az = side * (TAKE.azSpread[0] + (TAKE.azSpread[1] - TAKE.azSpread[0]) * rnd());
    const el = TAKE.elSpread[0] + (TAKE.elSpread[1] - TAKE.elSpread[0]) * rnd();
    return { az: round(az, 1), el: round(el, 1), aim: false };
  };
  // round 6 (lane TUNE): a bubble or a card press with no aim of his takes the next point of the even spread over the
  // video's face (sync/plan.js spreadPlace), as the generated plan does; a word keeps its own place above, and the
  // draws above are still taken for every press so a word lands where it did
  const spreadSeed = seedOf('spread:take:' + id + ':' + (n == null ? '' : n));
  let spreadN = 0;
  const placeTarget = (p) => {
    const w = place(p);
    if (w.aim) return w;
    const s = spreadPlace(spreadN++, spreadSeed, FACE_DEFAULT);
    return { az: round(s.az, 1), el: round(s.el, 1), aim: false };
  };
  const beatIndex = (t) => {
    let lo = 0, hi = beats.length;
    while (lo < hi) { const m = (lo + hi) >> 1; if (beats[m] < t) lo = m + 1; else hi = m; }
    if (lo > 0 && (lo >= beats.length || Math.abs(beats[lo - 1] - t) <= Math.abs(beats[lo] - t))) lo--;
    return Math.max(0, Math.min(beats.length - 1, lo));
  };

  const plan = [];
  const words = [];
  const choices = wordChoices(heard, pool);
  const fallback = choices.triggers.length ? choices.triggers : cleanPool(pool);
  const used = new Set();
  let nextTrigger = 0;
  for (const p of taps) {
    const popAt = round(p.t);
    const at = round(Math.max(0, p.t - PLAY.leadS));
    const where = p.kind === 'word' ? place(p) : placeTarget(p);
    if (p.kind === 'word') {
      // round 6 (lane TRACKS): a press that carries its own text (an author's subliminal) keeps it
      const h = p.text ? null : nearestWord(choices, p.t, used);
      let text = p.text || (h ? h.text : null);
      if (!text && fallback.length) { text = fallback[nextTrigger % fallback.length]; nextTrigger++; }
      if (!text) continue;
      const w = { text, popAt, at, src: h ? 'heard' : 'placed', strong: h ? !!h.strong : true, heardAt: h ? round(h.t) : null };
      if (where.aim) w.aim = { az: where.az, el: where.el };
      words.push(w);
      continue;
    }
    const nB = beatIndex(p.t);
    const entry = { type: p.kind === 'card' ? 'card' : 'bubble', at, popAt, az: where.az, el: where.el, cards: [] };
    if (where.aim) entry.aim = { az: where.az, el: where.el };
    if (entry.type === 'card') {
      const edge = edgeOf(where.az, where.el);
      entry.cards.push({ cutAt: round(Math.max(travelEnd(beats, nB, beatS, per, snares), p.t + PLAY.cardFlightS)), az: round(edge.az, 1), el: round(edge.el, 1) });
    } else {
      entry.kind = p.bubble || nextKind();   // round 6: a press may say its bubble's kind
      if (p.text) entry.text = p.text;       // and a subliminal bubble its word
      if (entry.kind === 'flash') {
        // where its cards fly when it is shot (the play lane times them from the shot itself): as the generated plan
        const centre = clamp(where.az * 0.4, -PLAY.strikeAzDeg + 16, PLAY.strikeAzDeg - 16);
        let m0 = nB + 1;
        while (m0 < beats.length && beats[m0] < p.t + PLAY.flightS - 1e-6) m0++;
        const land = landings(beats, m0, PLAY.flashCards, per, snares);
        for (let c = 0; c < PLAY.flashCards; c++) {
          const u = PLAY.flashCards === 1 ? 0 : (c / (PLAY.flashCards - 1)) * 2 - 1;
          const cutAt = c < land.length ? Math.max(beats[land[c]], p.t + PLAY.flightS) : p.t + PLAY.flightS + 2 * c * beatS;
          entry.cards.push({ cutAt: round(cutAt), az: round(centre + u * 15, 1), el: round(clamp(-4 + 3 * (1 - u * u), -10, 6), 1) });
        }
      }
    }
    plan.push(entry);
  }
  plan.sort((a, b) => a.at - b.at);
  words.sort((a, b) => a.popAt - b.popAt);

  const counts = { presses: raw.length, bubble: 0, card: 0, word: 0, merged: 0, snapped: 0, aimed: 0, unmapped: raw.length - snapped.length };
  for (const p of snapped) counts.merged += p.merged;
  for (const p of taps) { counts[p.kind]++; if (p.snap) counts.snapped++; if (inWindow(p.az, p.el)) counts.aimed++; }
  return {
    format: HAND_FORMAT, id, take: n, offsetS: round(offsetS),
    grid: { bpm: grid.bpm, offset: grid.beats ? grid.beats[0] : grid.offset, beatsPerBar: per },
    source: { level: !!level, words: Array.isArray(heard) && heard.length > 0 },
    plan, words,
    taps: taps.map((p) => ({ t: round(p.t), raw: round(p.raw), snap: p.snap, kind: p.kind, hand: p.hand, button: p.button, merged: p.merged,
      az: p.az == null ? null : round(p.az, 1), el: p.el == null ? null : round(p.el, 1) })),
    counts,
  };
}
