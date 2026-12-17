/* ============================================================================
 * dome/cut/words/plan.js - the word plan of the cut game (lane WORDS, round 2;
 * lane WORDSHOT, round 4: the words are shooting targets). Pure: no three.js,
 * no DOM, so node tests import it bare.
 *
 * Two kinds of words become targets:
 *   heard    what the video says, with its time (levels/<id>.words.json,
 *            `cut-words/1`, made by the kit's analyze/words/ from the private
 *            Afterimage listening pipeline). Only the words worth betting on
 *            (`sure`) are used. A heard word shows flat on the video the moment
 *            it is said and lifts off before the first fitting kick after it.
 *   placed   trigger words from the dome's own pools (the preset's words, else
 *            CCP Default's subliminal pool, dome/air/words.js), never a list of
 *            our own, put on strong kicks at phrase ends and section starts when
 *            the video says little. A placed word shows two beats before it
 *            lifts off.
 *
 * Round 4 timing (the owner: "we time each spown to the bass beat, a bit
 * before, so we shoot it on beat"): every word lifts off the video PLAY.leadS
 * before a KICK of the level (cut.level.onsets.kick, the strong ones first; the
 * grid's beats where there is no level) and is fully formed on that kick.
 * Then it drifts slowly out toward the player, growing (WORDPLAN.driftS, to
 * about two and a half metres, never to arm's length: the owner found things
 * too small and too close), hangs there (hangS) and melts (meltS) if nobody
 * shot it. It can be shot all the while, printed on the video included.
 *
 * planWords() makes cut.words as the contract defines it (core/contract.js,
 * ROUND 2): { id, text, showAt, flyAt, cutAt, az, el, strong, src, card }.
 * flyAt is a kick minus PLAY.leadS; cutAt is the first beat at least driftS
 * later, when the word reaches the place where it hangs; az and el are that
 * place, away from any target of the bubble plan that ripens then. About one
 * word in four rides a picture card instead (card 'planIndex.cardIndex'): a
 * lone card of the round 4 plan (type 'card', key 'i.0') or a card of a round 3
 * bubble; a flash bubble's cards exist only once it is shot, so no word rides
 * them.
 *
 * Calm density (the owner: a zen experience; at most one or two words in the
 * air): a word every 2 bars at most in a drop, every 4 in a build or the intro,
 * every 8 in a break, none in an outro, and never more than WORDPLAN.maxAir
 * words on screen at once. Placed words keep twice those gaps from every heard
 * word, so they only fill where the video is quiet.
 * ==========================================================================*/

import { PLAY, beatCount, beatTime, beatAt } from '../core/contract.js';

export const WORDPLAN = Object.freeze({
  sure: 0.6,               // a heard word with no `sure` flag needs this conf
  holdS: 0.3,              // a heard word stays on the video at least this long after it ends
  maxHoldS: 3,             // and is dropped when no kick lets it lift off within this
  openBeats: 8,            // nothing lifts off in the first two bars of a track
  tailS: 0.6,              // nor reaches its place this close to its end
  pairGapS: 0.6,           // heard words this close that make a pool phrase ("quiet mind") become one target
  phraseWords: 5,          // ... of at most this many words
  maxChars: 13,            // a target longer than this never flies (it would not fit)
  minLetters: 3,           // a shorter heard word flies only when it is a trigger
  rideEvery: 4,            // one word in this many rides a card
  rideLeadS: [0.3, 4.5],   // a rider's card appears this long after the word shows (it is read first)
  // round 4: the kick and the life in the air
  leadS: PLAY.leadS,       // a word lifts off this long before its kick and is fully formed on it
  kickMin: 0.45,           // a level kick weaker than this is not a kick to plan on
  strongKick: 0.8,         // the strong ones, taken first
  onBeatS: 0.07,           // a kick this near a grid beat is on it (inside the contract's ONBEAT_S)
  placedShowBeats: 2,      // a placed word is printed on the video this many beats before it lifts off
  driftS: 2.4,             // the least time a word drifts from the video to where it hangs
  hangS: 2.8,              // it hangs there this long
  meltS: 0.8,              // then melts over this when nobody shot it
  maxAir: 2,               // never more words than this on screen at once (shown, drifting or hanging)
  clearDeg: 12,            // a lone word hangs this far (az weighted) from a plan target that ripens within clearS
  clearS: 1.2,
  avoidS: 0.12,            // a word prefers a kick no plan target ripens on (within this), when the window has another
  // where a lone word hangs, degrees: beside the video (which stays in sight in the middle) or low below it
  spots: Object.freeze([[-22, -3], [-22, 5], [-22, 13], [-14, -3], [-14, 5], [-14, 13], [14, -3], [14, 5], [14, 13], [22, -3], [22, 5], [22, 13],
    [-6, -7], [6, -7]].map((p) => Object.freeze(p))),
  horizonS: 600,           // with no track length (free play) words are planned this far
});

/** Bars between words by the kind of section (energy decides for an unknown kind); placed words keep twice. */
export const GAP_BARS = Object.freeze({ drop: 2, build: 4, intro: 4, break: 8, float: 8, outro: Infinity });

/** A few words that never fly alone however sure: they carry no picture. */
const QUIET = new Set(['the', 'and', 'but', 'for', 'are', 'was', 'its', "it's", 'not', 'can', 'got', 'get', 'this', 'that', 'with',
  'have', 'has', 'had', 'from', 'than', 'then', 'there', 'they', 'them', 'were', 'what', 'when', 'just', 'like', 'yeah', 'gonna', 'into',
  'her', 'his', 'him', 'she', "she's", 'you', 'your', 'our', 'who', 'how', 'why', 'all', 'one', 'out', 'off', 'say', 'says', 'goes', 'does',
  'more', 'those', 'other', 'only', 'very', 'too', 'onto', "that's", "there's", 'here', 'some', 'such']);

const norm = (s) => String(s || '').toLowerCase().replace(/[^\p{L}\p{N}' ]+/gu, '').replace(/\s+/g, ' ').trim();
const letters = (s) => (String(s).match(/\p{L}/gu) || []).length;

/** The section in force at t (the last that began at or before it), or null. */
export function sectionAt(sections, t) {
  let s = null;
  if (Array.isArray(sections)) for (const x of sections) { if (x && x.t <= t + 1e-9) s = x; else if (x && x.t > t) break; }
  return s;
}

/** Bars between words where the section is s (placed = the placed words' wider gap). */
export function gapBars(s, placed = false) {
  let g;
  if (s && Object.prototype.hasOwnProperty.call(GAP_BARS, s.kind)) g = GAP_BARS[s.kind];
  else { const e = s && Number.isFinite(s.energy) ? s.energy : 0.6; g = e >= 0.8 ? 2 : e >= 0.45 ? 4 : 8; }
  return placed ? g * 2 : g;
}

/** The index of the first beat at or after t. */
export function beatAtOrAfter(grid, t) { return beatCount(grid, t - 1e-6); }

/** A small seeded random (mulberry32), so the same inputs always give the same plan. */
export function seeded(seed) {
  let a = seed >>> 0;
  return () => { a = (a + 0x6d2b79f5) >>> 0; let x = a; x = Math.imul(x ^ (x >>> 15), x | 1); x ^= x + Math.imul(x ^ (x >>> 7), x | 61); return ((x ^ (x >>> 14)) >>> 0) / 4294967296; };
}
export function hashString(s) { let h = 2166136261; for (const c of String(s)) { h ^= c.codePointAt(0); h = Math.imul(h, 16777619); } return h >>> 0; }

/** The trigger pool cleaned: trimmed, upper-cased, no repeats. */
export function cleanPool(pool) {
  const out = [], seen = new Set();
  for (const p of Array.isArray(pool) ? pool : []) {
    if (typeof p !== 'string') continue;
    const s = p.replace(/\s+/g, ' ').trim();
    if (!s || s.length > 24 || seen.has(norm(s))) continue;
    seen.add(norm(s)); out.push(s.toUpperCase());
  }
  return out;
}

/**
 * The heard words worth flying, as candidates { text, t, end, conf, strong, score }: sure words only, a pool phrase said
 * word by word joined into one, short and quiet words dropped unless they are triggers. score ranks them: a trigger
 * first, then the surer, the longer and the more often said.
 */
export function heardCandidates(heard, pool) {
  const triggers = new Set(cleanPool(pool).map(norm));
  const list = (Array.isArray(heard) ? heard : [])
    .filter((h) => h && typeof h.text === 'string' && Number.isFinite(h.t))
    .map((h) => ({ text: h.text.trim(), t: +h.t, end: Number.isFinite(h.end) ? Math.max(+h.t, +h.end) : +h.t, conf: Number.isFinite(h.conf) ? +h.conf : 0,
      sure: typeof h.sure === 'boolean' ? h.sure : (Number.isFinite(h.conf) && h.conf >= WORDPLAN.sure) }))
    .sort((a, b) => a.t - b.t);
  // how often the video says each word: a hook it repeats is worth more than a word said once
  const said = new Map();
  for (const h of list) if (h.sure) { const n = norm(h.text); said.set(n, (said.get(n) || 0) + 1); }
  const out = [];
  for (let i = 0; i < list.length; i++) {
    const a = list[i];
    if (!a.sure) continue;
    // a trigger phrase of the pool said word by word ("good girl", "drop for cock") becomes one target
    let joined = null;
    for (let L = Math.min(WORDPLAN.phraseWords, list.length - i); L >= 2 && !joined; L--) {
      const run = list.slice(i, i + L);
      if (!run.every((w, k) => w.sure && (k === 0 || w.t - run[k - 1].end <= WORDPLAN.pairGapS))) continue;
      const text = run.map((w) => w.text).join(' ');
      if (triggers.has(norm(text)) && text.length <= WORDPLAN.maxChars) joined = { run, text };
    }
    if (joined) {
      const { run, text } = joined;
      out.push({ text: text.toUpperCase(), t: run[0].t, end: run[run.length - 1].end, conf: Math.min(...run.map((w) => w.conf)), strong: true,
        score: 3 + Math.min(...run.map((w) => w.conf)) + 1 });
      i += run.length - 1; continue;
    }
    const n = norm(a.text);
    const strong = triggers.has(n);
    if (!strong && (letters(a.text) < WORDPLAN.minLetters || QUIET.has(n))) continue;
    if (a.text.length > WORDPLAN.maxChars) continue;
    out.push({ text: a.text.toUpperCase(), t: a.t, end: a.end, conf: a.conf, strong,
      score: (strong ? 3 : 0) + a.conf + 0.15 * Math.min(8, letters(a.text)) + ((said.get(n) || 0) >= 3 ? 0.5 : 0) });
  }
  return out;
}

/**
 * The kicks a word may ripen on, time-sorted { t, s } (s the strength 0..1): the level's kick onsets at or above
 * WORDPLAN.kickMin (cut.level.onsets.kick, pairs [t, s]); with no level kicks, the grid's beats (a downbeat counts as
 * strong). Only kicks in [from, to].
 */
export function kickList(level, grid, from = 0, to = Infinity) {
  const out = [];
  const raw = level && level.onsets && Array.isArray(level.onsets.kick) ? level.onsets.kick : null;
  if (raw && raw.length) {
    let lastT = -Infinity;
    for (const p of raw) {
      let t = Array.isArray(p) ? Number(p[0]) : Number(p && p.t);
      const s = Array.isArray(p) ? Number(p[1]) : Number(p && p.s);
      if (!Number.isFinite(t) || !(s >= WORDPLAN.kickMin)) continue;
      if (grid) {
        // only a kick on a beat of the grid ripens a word, and it ripens exactly on that beat: cut.judge reads the grid,
        // so the natural shot is then PERFECT (an off-beat, syncopated kick would never be)
        const b = beatAt(grid, t);
        if (Math.abs(b.err) > WORDPLAN.onBeatS) continue;
        const bt = beatTime(grid, b.nearest);
        if (bt != null) t = bt;
      }
      if (t < from || t > to || t <= lastT + 1e-6) continue;
      lastT = t;
      out.push({ t, s });
    }
    if (out.length) return out;
  }
  if (!grid) return out;
  const per = grid.beatsPerBar || 4;
  for (let n = beatAtOrAfter(grid, from); ; n++) {
    const t = beatTime(grid, n);
    if (t == null || t > to) break;
    out.push({ t, s: n % per === 0 ? 0.9 : 0.6 });
    if (out.length > 20000) break;
  }
  return out;
}

/**
 * Kicks that suit a placed word, as { t, s, score }: a strong kick in the last bar of a four-bar phrase, or in the bar
 * a section begins. score ranks them (phrase end 2, section start 1.5, plus the kick's strength).
 */
export function placedKicks(grid, level, from, to) {
  const per = grid.beatsPerBar || 4;
  const barOf = (t) => Math.floor((beatCount(grid, t + 1e-6) - 1) / per);
  const startBars = new Set();
  for (const s of grid.sections || []) { if (s && Number.isFinite(s.t)) startBars.add(barOf(s.t + 0.05)); }
  const out = [];
  for (const k of kickList(level, grid, from, to)) {
    if (k.s < WORDPLAN.strongKick) continue;
    const bar = barOf(k.t);
    let score = 0;
    if (bar % 4 === 3) score += 2;
    if (startBars.has(bar)) score += 1.5;
    if (score <= 0) continue;
    out.push({ t: k.t, s: k.s, score: score + k.s });
  }
  return out;
}

/** Kept for older callers: the placed kicks as { n, score } with n the beat nearest the kick. */
export function placedBeats(grid, level, fromN, toN) {
  const a = beatTime(grid, Math.max(0, fromN)), b = beatTime(grid, toN);
  return placedKicks(grid, level, a == null ? 0 : a, b == null ? Infinity : b).map((k) => ({ n: beatAtOrAfter(grid, k.t - 0.1), score: k.score }));
}

const DEG = Math.PI / 180;
/** Where az and el (degrees) sit, in metres from the seated eye (-Z ahead, +Y up). */
export function pointAt(azDeg, elDeg, dist, out = { x: 0, y: 0, z: 0 }) {
  const a = azDeg * DEG, e = elDeg * DEG, ce = Math.cos(e);
  out.x = dist * ce * Math.sin(a); out.y = dist * Math.sin(e); out.z = -dist * ce * Math.cos(a);
  return out;
}

/**
 * A lone word's place: the spot farthest from every plan target ripening near its arrival (targets
 * [{ t, az, el }], the cutAt of round 3 cards or the popAt of round 4 targets), the seeded order breaking ties.
 */
export function pickSpot(cutAt, targets, rand, lastAz = null) {
  const spots = [];
  for (const [az, el] of WORDPLAN.spots) spots.push({ az, el, k: rand() });
  let best = null, bestD = -1;
  for (const s of spots) {
    let d = Infinity;
    for (const c of targets) {
      const ct = Number.isFinite(c.t) ? c.t : c.cutAt;
      if (Math.abs(ct - cutAt) > WORDPLAN.clearS) continue;
      d = Math.min(d, Math.hypot((s.az - c.az) / 1.6, s.el - c.el));
    }
    const fine = d >= WORDPLAN.clearDeg;
    // among the clear spots, prefer the other side from the last word (variety) and then the seeded order
    const side = lastAz == null || Math.sign(s.az) !== Math.sign(lastAz) ? 1 : 0;
    const v = (fine ? 1000 : Math.min(d, 999)) + side * 2 + s.k;
    if (v > bestD) { bestD = v; best = s; }
  }
  return { az: best.az, el: best.el };
}

/** The life of a lone word on screen: [showAt, goneAt]. */
export function lifeOf(w) { return [w.showAt, w.cutAt + WORDPLAN.hangS + WORDPLAN.meltS]; }

/**
 * The cards a word may ride, from the bubble plan: { key, at (it appears), popAt, cutAt (it reaches the edge, or an
 * estimate), az, el }. A round 4 lone card (type 'card') is key 'i.0'; a round 3 bubble (no kind) offers each card
 * 'i.j'; a round 4 bubble's cards (a flash) exist only when it is shot and are never offered.
 */
export function rideHosts(plan) {
  const out = [];
  if (!Array.isArray(plan)) return out;
  plan.forEach((e, i) => {
    if (!e) return;
    if (e.type === 'card') {
      const popAt = Number(e.popAt), at = Number.isFinite(Number(e.at)) ? Number(e.at) : popAt - PLAY.leadS;
      if (!Number.isFinite(popAt)) return;
      out.push({ key: i + '.0', at, popAt, cutAt: popAt + PLAY.flightS, az: e.az, el: e.el, lone: true });
    } else if (e.kind == null && Array.isArray(e.cards)) {
      e.cards.forEach((c, j) => { if (c && Number.isFinite(c.cutAt)) out.push({ key: i + '.' + j, at: e.popAt, popAt: e.popAt, cutAt: c.cutAt, az: c.az, el: c.el, lone: false }); });
    }
  });
  return out;
}

/** The plan's targets with the time each ripens and where, for the spot picker. */
function planTargets(plan) {
  const out = [];
  if (!Array.isArray(plan)) return out;
  for (const e of plan) {
    if (!e) continue;
    if (Number.isFinite(e.popAt)) out.push({ t: e.popAt, az: e.az, el: e.el });
    if (e.kind == null && Array.isArray(e.cards)) for (const c of e.cards) if (c && Number.isFinite(c.cutAt)) out.push({ t: c.cutAt, az: c.az, el: c.el });
  }
  return out;
}

/**
 * The plan. heard: the words file's `heard` list (or []); pool: the trigger words (the preset's or CCP Default's);
 * grid: cut.grid; level: cut.level or null; plan: cut.plan (the bubbles, sorted as setPlan sorts them) or null;
 * duration: the track's length in seconds or null. Returns cut.words entries sorted by showAt.
 */
export function planWords({ heard = [], pool = [], grid, level = null, plan = null, duration = null, seed = 0, extra = [] } = {}) {
  if (!grid) return [];
  const per = grid.beatsPerBar || 4;
  const lead = WORDPLAN.leadS;
  const triggers = cleanPool(pool);
  const end = Number.isFinite(duration) && duration > 0 ? duration - WORDPLAN.tailS : WORDPLAN.horizonS;
  const rand = seeded(hashString('words:' + seed + ':' + (level && level.id ? level.id : '')));
  const sections = grid.sections || [];
  const beatS = 60 / (grid.bpm || 100);
  const cutFor = (flyAt) => { const n = beatAtOrAfter(grid, flyAt + WORDPLAN.driftS); const t = beatTime(grid, n); return t == null ? flyAt + WORDPLAN.driftS : t; };
  const barOf = (t) => Math.floor((beatCount(grid, t + 1e-6) - 1) / per);
  const ripen = Array.isArray(plan) ? plan.filter((e) => e && Number.isFinite(e.popAt)).map((e) => e.popAt) : [];
  const busyKick = (t) => ripen.some((p) => Math.abs(p - t) <= WORDPLAN.avoidS);
  const firstFly = (beatTime(grid, WORDPLAN.openBeats) ?? 0) - lead;

  const taken = [];   // { bar, life, placed } of every word accepted so far
  const clear = (flyAt, life, placed) => {
    const bar = barOf(flyAt + lead);
    const sec = sectionAt(sections, flyAt + lead);
    const gap = gapBars(sec, false), wide = gapBars(sec, placed);
    if (!Number.isFinite(gap)) return false;
    let over = 0;
    for (const w of taken) {
      // a placed word keeps the wide gap from a heard word, the plain gap from another placed word
      if (Math.abs(w.bar - bar) < (placed && !w.placed ? wide : gap)) return false;
      if (w.life[0] < life[1] && life[0] < w.life[1]) over++;
    }
    return over < WORDPLAN.maxAir;
  };
  const words = [];
  const accept = (w, placed) => {
    const life = lifeOf(w);
    if (w.cutAt > end || w.flyAt < firstFly - 1e-9 || !clear(w.flyAt, life, placed)) return false;
    taken.push({ bar: barOf(w.flyAt + lead), life, placed });
    words.push(w);
    return true;
  };

  // 1. heard words, the surest and the triggers first: each lifts off before the strongest fitting kick after it
  const cands = heardCandidates(heard, triggers).sort((a, b) => (b.score - a.score) || (a.t - b.t));
  const kicksAll = kickList(level, grid, 0, end + lead);
  for (const c of cands) {
    const lo = c.end + WORDPLAN.holdS + lead, hi = c.t + WORDPLAN.maxHoldS + lead;
    const win = kicksAll.filter((k) => k.t >= lo - 1e-9 && k.t <= hi + 1e-9);
    if (!win.length) continue;
    // strong kicks first, a kick no plan target ripens on before one that is taken, then the earliest
    const order = win.slice().sort((a, b) => ((b.s >= WORDPLAN.strongKick) - (a.s >= WORDPLAN.strongKick))
      || (busyKick(a.t) - busyKick(b.t)) || (a.t - b.t));
    for (const k of order) {
      const flyAt = k.t - lead;
      if (accept({ text: c.text, showAt: c.t, flyAt, cutAt: cutFor(flyAt), strong: c.strong, src: 'heard' }, false)) break;
    }
  }

  // 2. placed trigger words where the video is quiet, in time order so they spread evenly
  const fits = triggers.filter((x) => x.length <= WORDPLAN.maxChars);
  // pass 30 (FRAMES): the title's words (`extra`, words/title.js) come behind the trigger words: two triggers, then one
  // title word, round the pool (a level places only a few words, so a title word put after all the triggers never flew)
  const inPool = new Set(fits);
  const after = cleanPool(extra).filter((x) => x.length <= WORDPLAN.maxChars && !inPool.has(x));
  if (fits.length || after.length) {
    let order = fits.slice();
    for (let i = order.length - 1; i > 0; i--) { const j = Math.floor(rand() * (i + 1)); [order[i], order[j]] = [order[j], order[i]]; }
    if (after.length) order = titleBehind(order, after);
    let k = 0, prev = '';
    for (const kk of placedKicks(grid, level, firstFly + lead, end + lead)) {
      if (busyKick(kk.t)) continue;
      const flyAt = kk.t - lead;
      const showAt = Math.max(0, flyAt - WORDPLAN.placedShowBeats * beatS);
      let text = order[k % order.length];
      if (text === prev && order.length > 1) text = order[(k + 1) % order.length];
      if (accept({ text, showAt, flyAt, cutAt: cutFor(flyAt), strong: true, src: 'placed' }, true)) { prev = text; k++; }
    }
  }

  words.sort((a, b) => a.flyAt - b.flyAt || a.showAt - b.showAt);

  // 3. about one in four rides a picture card; the rest get a clear place to hang
  const hosts = rideHosts(plan).map((h) => ({ ...h, used: false }));
  const targets = planTargets(plan);
  let lastAz = null;
  words.forEach((w, i) => {
    w.card = null;
    if (hosts.length && i % WORDPLAN.rideEvery === WORDPLAN.rideEvery - 1) {
      const lo = w.showAt + WORDPLAN.rideLeadS[0], hi = w.showAt + WORDPLAN.rideLeadS[1];
      const pick = hosts.find((c) => !c.used && c.at >= lo && c.at <= hi && c.cutAt <= end
        && !words.some((o) => o !== w && Math.abs(barOf(o.flyAt + lead) - barOf(c.popAt)) < 1));
      if (pick) {
        pick.used = true;
        w.card = pick.key; w.flyAt = pick.at; w.cutAt = pick.cutAt; w.az = pick.az; w.el = pick.el;
        if (w.src === 'placed') w.showAt = Math.max(0, pick.at - WORDPLAN.placedShowBeats * beatS);
        return;
      }
    }
    const spot = pickSpot(w.cutAt, targets, rand, lastAz);
    w.az = spot.az; w.el = spot.el; lastAz = spot.az;
  });

  words.sort((a, b) => a.showAt - b.showAt || a.flyAt - b.flyAt);
  return words.map((w, i) => ({
    id: 'w' + i, text: w.text,
    showAt: w.showAt, flyAt: w.flyAt, cutAt: w.cutAt,   // flyAt is a kick minus the lead, never rounded off it
    az: w.az, el: w.el, strong: !!w.strong, src: w.src, card: w.card,
  }));
}

/**
 * Round 5 (lane TAKE): the words of a hand-made level, exactly those and no others. words: level.handWords, each
 * { text, popAt (the moment he pressed for it, snapped: it is fully formed then, the natural shot), src 'heard' |
 * 'placed', heardAt (when the video says it, or null), strong, aim? { az, el } }. A word lifts off PLAY.leadS before
 * its popAt; a heard word is printed on the video from the moment it is said (when that is before it lifts off), a
 * placed one WORDPLAN.placedShowBeats beats before; it hangs where he aimed (clamped into the seated window), else
 * at the clearest spot as planWords places a lone word. No word rides a card. Returns cut.words entries by showAt.
 */
export function planHandWords({ words = [], grid, plan = null, duration = null } = {}) {
  if (!grid || !Array.isArray(words)) return [];
  const lead = WORDPLAN.leadS;
  const beatS = 60 / (grid.bpm || 100);
  const end = Number.isFinite(duration) && duration > 0 ? duration : Infinity;
  const cutFor = (flyAt) => { const n = beatAtOrAfter(grid, flyAt + WORDPLAN.driftS); const t = beatTime(grid, n); return t == null ? flyAt + WORDPLAN.driftS : t; };
  const targets = planTargets(plan);
  const rand = seeded(hashString('hand:' + words.length + ':' + (words[0] && words[0].popAt)));
  const clampTo = (v, a, b) => (v < a ? a : v > b ? b : v);
  const list = words.filter((w) => w && typeof w.text === 'string' && w.text.trim() && Number.isFinite(Number(w.popAt)) && Number(w.popAt) < end)
    .slice().sort((a, b) => a.popAt - b.popAt);
  let lastAz = null;
  const out = list.map((w) => {
    const popAt = Number(w.popAt);
    const flyAt = Math.max(0, popAt - lead);
    const heardAt = Number(w.heardAt);
    let showAt = w.src === 'heard' && Number.isFinite(heardAt) && heardAt <= flyAt - 0.2 ? heardAt : flyAt - WORDPLAN.placedShowBeats * beatS;
    showAt = Math.max(0, Math.min(showAt, flyAt));
    const cutAt = cutFor(flyAt);
    let az, el;
    if (w.aim && Number.isFinite(Number(w.aim.az)) && Number.isFinite(Number(w.aim.el))) {
      az = clampTo(Number(w.aim.az), -PLAY.spawnAzDeg, PLAY.spawnAzDeg);
      el = clampTo(Number(w.aim.el), PLAY.spawnElDeg[0], PLAY.spawnElDeg[1]);
    } else {
      const spot = pickSpot(cutAt, targets, rand, lastAz);
      az = spot.az; el = spot.el;
    }
    lastAz = az;
    return { text: w.text.trim().toUpperCase(), showAt, flyAt, cutAt, az, el, strong: !!w.strong, src: w.src === 'heard' ? 'heard' : 'placed', card: null };
  });
  out.sort((a, b) => a.showAt - b.showAt || a.flyAt - b.flyAt);
  return out.map((w, i) => ({ id: 'w' + i, ...w }));
}

/** Pass 30 (lane FRAMES): the placed order with the title's words behind the triggers: TITLE_EVERY triggers, then one
 *  title word, until both lists are used (the title words cycle while triggers remain; a pool with no trigger is the
 *  title's words alone). Pure. */
export const TITLE_EVERY = 2;
export function titleBehind(triggers, title) {
  if (!title.length) return triggers.slice();
  if (!triggers.length) return title.slice();
  const out = [];
  let k = 0, used = 0;
  for (let i = 0; i < triggers.length; i++) {
    out.push(triggers[i]);
    if ((i + 1) % TITLE_EVERY === 0) { out.push(title[k % title.length]); k++; used++; }
  }
  for (; used < title.length; used++, k++) out.push(title[k % title.length]);
  return out;
}

/**
 * Pass 30 (lane FRAMES): a catalogue track level's own words (planHandWords) with the title's words placed where they
 * leave room: a title word (from planWords with only the title in its pool) is kept when it lifts off at least
 * TITLE_GAP_BARS bars from every word of the level and rides no card, and no more of them than TITLE_ROUNDS times the
 * title's words (spread evenly over the room, so a level with no words of its own is not filled with the title).
 * Returns cut.words entries by showAt, ids anew.
 */
export const TITLE_GAP_BARS = 2;
/** A track level flies each title word at most this many times (spread evenly over the level's room). */
export const TITLE_ROUNDS = 2;
export function mergeTitleWords(own = [], title = [], grid = null) {
  const per = (grid && grid.beatsPerBar) || 4;
  const gapS = TITLE_GAP_BARS * per * 60 / ((grid && grid.bpm) || 100);
  const room = title.filter((w) => !w.card && own.every((o) => Math.abs(o.flyAt - w.flyAt) >= gapS)).sort((a, b) => a.flyAt - b.flyAt);
  const cap = TITLE_ROUNDS * new Set(title.map((w) => w.text)).size;
  const keep = room.length <= cap ? room : Array.from({ length: cap }, (_, i) => room[Math.floor((i + 0.5) * room.length / cap)]);
  const all = [...own.map((w) => ({ ...w })), ...keep.map((w) => ({ ...w }))];
  all.sort((a, b) => a.showAt - b.showAt || a.flyAt - b.flyAt);
  return all.map((w, i) => ({ ...w, id: 'w' + i }));
}

/** Numbers for a probe or a test: counts, the most words lifting off in one bar, the most on screen at once, riders. */
export function wordStats(words, grid) {
  const per = (grid && grid.beatsPerBar) || 4;
  const bars = new Map();
  let riders = 0, heard = 0, placed = 0;
  const lone = [];
  for (const w of words || []) {
    const bar = Math.floor((beatCount(grid, w.flyAt + WORDPLAN.leadS + 1e-6) - 1) / per);
    bars.set(bar, (bars.get(bar) || 0) + 1);
    if (w.card) riders++; else lone.push(lifeOf(w));
    if (w.src === 'heard') heard++; else placed++;
  }
  let maxAir = 0;
  for (const a of lone) { let k = 0; for (const b of lone) if (b[0] <= a[0] + 1e-9 && a[0] < b[1]) k++; maxAir = Math.max(maxAir, k); }
  return { words: (words || []).length, heard, placed, riders, perBarMax: bars.size ? Math.max(...bars.values()) : 0, maxAir };
}
