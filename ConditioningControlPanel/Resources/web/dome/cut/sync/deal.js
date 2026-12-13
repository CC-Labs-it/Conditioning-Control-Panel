/* ============================================================================
 * dome/cut/sync/deal.js - the plan the sync lane deals (lane LEVELS, round
 * 10). Pure: no three.js, no DOM; node tests import it bare.
 *
 * The owner, after playing the catalogue levels: "we should have 3 levels of
 * difficulty, this one is the first one (easy) adapt the levels adding more
 * effects and targets to pop on beat for the other 2 (more hectic the more
 * difficult it is)", and "keep the bubbles and targets slightly closer to the
 * center when they spown".
 *
 *   placeInward(plan, face, seed)  the plan in force: every entry the owner did
 *       not aim takes the next point of the even spread over the face the video
 *       hangs at (sync/plan.js spreadPlace, which keeps SPREAD.inward of the
 *       rim free since round 10), in plan order, so a level made on round 6's
 *       wider spread comes in nearer the middle. Its times, kinds and cards'
 *       times stay; its cards' places shift by what its own place moved. An
 *       entry with an aim (his take) is the same object, never moved. For an
 *       analysed level the seed is the planner's own, so the places are what
 *       makePlan makes today.
 *   dealPlan({ plan, beats, ... difficulty })  easy: the same array. medium and
 *       hard: every entry of the plan kept (the same objects), plus targets
 *       added until the plan is DIFFICULTY[d].targets times its size or the
 *       beats run out. Each added target ripens ON a beat the analysis knows
 *       (a kick, then a snare, then a plain beat of the grid; the strongest
 *       first), never within a sixteenth of a target already there, never more
 *       than perBar ripening in one bar, never more than inAir in the air at
 *       once, never in a run of DEAL.unsteadyBars bars or more of beats the
 *       analyser was not sure of, never more than a bar before the first or
 *       after the last entry of the plan. A share `effects` of them are bubbles
 *       (the four kinds in turn, so a flash at most every fourth), the rest lone
 *       picture cards, placed by the same spread at least SPREAD.gapDeg from
 *       anything in the air with them. Seeded by the level's id and the
 *       difficulty: the same additions on every run. Sorted by at.
 *       Pass 20 (lane ROOM): THE BREATH. A bar that follows a bar holding perBar targets gets none of the added ones
 *       (the level's own stay where they are), so every busy peak is followed by room to breathe (breathe: false
 *       deals as before, for the count of what it costs).
 *   livePlan({ grid, duration, id, face })  a video with no beat analysis: the
 *       planner's own plan on the live beat (makePlan), which dealPlan then
 *       makes denser by the same numbers.
 *   dealStats(plan, beats, per, difficulty)  what a dealt plan holds (the logs,
 *       the tests, the probe).
 * ==========================================================================*/

import { PLAY, DIFFICULTY } from '../core/contract.js';
import { PLAN, KINDS, KICK_NEAR_S, KICK_MIN, SNARE_NEAR_S, SNARE_MIN, SPREAD, FACE_DEFAULT,
  beatsOf, hitsOnBeats, spreadPlace, spreadBox, seeded, seedOf, edgeOf, travelEnd, landings, makePlan } from './plan.js';

export const DEAL = Object.freeze({
  unsteadyBars: 2,     // a run of this many bars of beats the analyser was not sure of has no steady beat
  placeTries: 64,      // how many points of the spread an added target may walk to find room
});

const clamp = (v, a, b) => (v < a ? a : v > b ? b : v);
const r1 = (v) => Math.round(v * 10) / 10;
const r4 = (v) => Math.round(v * 1e4) / 1e4;
const hasAim = (e) => !!(e && e.aim && Number.isFinite(Number(e.aim.az)) && Number.isFinite(Number(e.aim.el)));
const isNum = (v) => typeof v === 'number' && Number.isFinite(v);

/** The seed a level's own places are spread with: the planner's for an analysed level, the take lane's for a hand one. */
export function spreadSeedOf(level, fallbackId = 'track') {
  if (!level) return seedOf('spread:' + fallbackId);
  if (level.hand) {
    const n = level.handInfo && level.handInfo.take != null ? level.handInfo.take : '';
    return seedOf('spread:take:' + level.id + ':' + n);
  }
  return seedOf('spread:' + level.id);
}

/** An entry moved to (az, el): a new object, its cards' places shifted with it and held in the strike zone. */
function moved(e, az, el) {
  const out = { ...e, az: r1(az), el: r1(el) };
  if (Array.isArray(e.cards) && e.cards.length) {
    let dAz = 0, dEl = 0;
    if (e.type === 'card') {
      const a = edgeOf(e.az, e.el), b = edgeOf(out.az, out.el);
      dAz = b.az - a.az; dEl = b.el - a.el;
    } else {
      const c0 = clamp(e.az * 0.4, -PLAY.strikeAzDeg + 16, PLAY.strikeAzDeg - 16), c1 = clamp(out.az * 0.4, -PLAY.strikeAzDeg + 16, PLAY.strikeAzDeg - 16);
      dAz = c1 - c0;
    }
    out.cards = e.cards.map((c) => (c && isNum(c.az) && isNum(c.el)
      ? { ...c, az: r1(clamp(c.az + dAz, -PLAY.strikeAzDeg, PLAY.strikeAzDeg)), el: r1(clamp(c.el + dEl, PLAY.strikeElDeg[0], PLAY.strikeElDeg[1])) }
      : c));
  }
  return out;
}

/** The plan in force for a face: entries he aimed kept as they are, the rest the spread's points in plan order. Pure. */
export function placeInward(plan, face = FACE_DEFAULT, seed = 0) {
  if (!Array.isArray(plan)) return plan;
  let k = 0;
  const p = { az: 0, el: 0 };
  return plan.map((e) => {
    if (!e || hasAim(e) || !isNum(e.az) || !isNum(e.el)) return e;
    spreadPlace(k++, seed >>> 0, face, p);
    return moved(e, p.az, p.el);
  });
}

function nearestIndex(beats, t) {
  let lo = 0, hi = beats.length;
  while (lo < hi) { const m = (lo + hi) >> 1; if (beats[m] < t) lo = m + 1; else hi = m; }
  if (lo > 0 && (lo >= beats.length || Math.abs(beats[lo - 1] - t) <= Math.abs(beats[lo] - t))) lo--;
  return Math.max(0, Math.min(beats.length - 1, lo));
}

/** When an entry has gone from the air: a bubble its flight to the edge at the difficulty's pace, a card its float, wait
 *  and dissolve. Pure. */
export function goneOf(e, beatS, approach = 1) {
  if (e.type === 'card') {
    const arrive = e.cards && e.cards[0] && isNum(e.cards[0].cutAt) ? e.cards[0].cutAt : e.popAt + Math.max(PLAN.cardTravelBeats * beatS, PLAN.cardTravelS);
    return arrive + PLAN.cardEdgeS;
  }
  return e.popAt + PLAY.approachBeats * approach * beatS;
}

/** The beats that lie in a run of `bars` bars or more of beats the analyser was not sure of (sure[n] === 0). Pure. */
export function unsteadyBeats(sure, count, per = 4, bars = DEAL.unsteadyBars) {
  const out = new Uint8Array(count);
  if (!Array.isArray(sure) && !ArrayBuffer.isView(sure)) return out;
  const need = Math.max(1, bars * per);
  let i = 0;
  while (i < count) {
    if (sure[i] !== 0) { i++; continue; }
    let j = i;
    while (j < count && sure[j] === 0) j++;
    if (j - i >= need) for (let k = i; k < j; k++) out[k] = 1;
    i = j;
  }
  return out;
}

/** The most spans [a, b) open at one instant inside [from, to), the candidate's own included. Pure. */
function peakWith(spans, from, to) {
  const open = spans.filter((s) => s[0] < to - 1e-6 && s[1] > from + 1e-6);
  let peak = 0;
  const points = [from];
  for (const s of open) if (s[0] > from) points.push(s[0]);
  for (const x of points) {
    let n = 1;
    for (const s of open) if (s[0] <= x + 1e-9 && s[1] > x + 1e-9) n++;
    if (n > peak) peak = n;
  }
  return peak;
}

/**
 * dealPlan({ plan, beats, per?, onsets?, sure?, duration?, difficulty, id?, face? }) -> the plan to deal. plan: the
 * plan in force (sorted by at); beats: every beat time the analysis (or the live beat) knows; onsets: { kick, snare }
 * [t, strength] lists; sure: the analyser's per-beat sureness. Easy (or nothing to add to): the same array.
 */
export function dealPlan({ plan, beats, per = 4, onsets = null, sure = null, duration = null, difficulty = 'easy', id = 'track', face = FACE_DEFAULT, breathe = true, breathAt = 0 }) {
  const D = DIFFICULTY[difficulty];
  if (!D || !(D.targets > 1) || !Array.isArray(plan) || !plan.length || !Array.isArray(beats) || beats.length < 8) return plan;
  const beatS = (beats[beats.length - 1] - beats[0]) / (beats.length - 1);
  const barS = beatS * per, sixteenth = beatS / 4;
  const want = Math.round(plan.length * D.targets) - plan.length;
  if (want <= 0) return plan;
  const kick = hitsOnBeats(beats, onsets && onsets.kick, KICK_NEAR_S);
  const snare = hitsOnBeats(beats, onsets && onsets.snare, SNARE_NEAR_S);
  const snares = onsets && Array.isArray(onsets.snare) && onsets.snare.length ? snare : null;
  const unsteady = unsteadyBeats(sure, beats.length, per);
  const pops = plan.map((e) => Number(e.popAt)).filter(isNum);
  const first = Math.min(...pops), last = Math.max(...pops);
  const bubbleGo = PLAY.approachBeats * D.approach * beatS;
  // a candidate's time in the air before its type is known: the longer of a bubble's flight and its own card's float
  const cardEnd = (n) => travelEnd(beats, n, beatS, per, snares) + PLAN.cardEdgeS;
  const endOf = (n) => Math.max(beats[n] + bubbleGo, cardEnd(n));

  // what is there already: its kick, its bar, its span in the air
  const taken = [];        // popAt of every target, kept sorted on insert
  const barCount = new Map();
  const spans = [];
  const bar = (t) => Math.floor(nearestIndex(beats, t) / per);
  const take = (t, span) => {
    let i = 0; while (i < taken.length && taken[i] < t) i++;
    taken.splice(i, 0, t);
    const b = bar(t); barCount.set(b, (barCount.get(b) || 0) + 1);
    spans.push(span);
  };
  for (const e of plan) if (isNum(e.popAt)) take(Number(e.popAt), [Number(e.at), goneOf(e, beatS, D.approach)]);
  const tooNear = (t) => taken.some((x) => Math.abs(x - t) < sixteenth - 1e-6);

  // the beats a target may be added on, kicks first, then snares, then the plain beats; the strongest first
  const rnd = seeded(seedOf('deal:' + id + ':' + difficulty));
  const cands = [];
  for (let n = 0; n < beats.length; n++) {
    const t = beats[n];
    if (t < first - barS - 1e-6 || t > last + barS + 1e-6) continue;
    if (t - PLAY.leadS < 0 || unsteady[n]) continue;
    if (isNum(duration) && duration > 0 && endOf(n) > duration - PLAN.tailS) continue;
    const rank = kick[n] >= KICK_MIN ? 0 : snare[n] >= SNARE_MIN ? 1 : 2;
    const s = rank === 0 ? kick[n] : rank === 1 ? snare[n] : 0;
    cands.push({ n, t, rank, s, r: rnd() });
  }
  cands.sort((a, b) => a.rank - b.rank || b.s - a.s || a.r - b.r);

  const picked = [];
  const addedIn = new Map();   // pass 20 (lane ROOM): added targets per bar, for the breath after a full bar
  const full = breathAt > 0 ? breathAt : D.perBar;   // a full bar: perBar targets (breathAt: another count, for a probe)
  for (const c of cands) {
    if (picked.length >= want) break;
    if (tooNear(c.t)) continue;
    const b = Math.floor(c.n / per);
    if ((barCount.get(b) || 0) >= D.perBar) continue;
    // pass 20 (lane ROOM, the owner's "an empty bar after every busy peak"): a bar that follows a full bar gets none of
    // the added targets, and a pick that would fill its bar is refused when the bar after it already has added ones
    if (breathe && ((barCount.get(b - 1) || 0) >= full || ((barCount.get(b) || 0) + 1 >= full && (addedIn.get(b + 1) || 0) > 0))) continue;
    const span = [c.t - PLAY.leadS, endOf(c.n)];
    if (peakWith(spans, span[0], span[1]) > D.inAir) continue;
    picked.push(c);
    take(c.t, span);
    addedIn.set(b, (addedIn.get(b) || 0) + 1);
  }
  if (!picked.length) return plan;
  picked.sort((a, b) => a.t - b.t);

  // the types in time order: a share `effects` bubbles, the kinds in turn; places from the spread, with room
  const kind0 = Math.floor(rnd() * KINDS.length);
  let acc = 0.5, kindN = 0, placeK = 0;
  const placeSeed = seedOf('spread:deal:' + id + ':' + difficulty);
  const placed = plan.filter((e) => isNum(e.az) && isNum(e.el)).map((e) => ({ az: hasAim(e) ? Number(e.aim.az) : e.az, el: hasAim(e) ? Number(e.aim.el) : e.el, a: Number(e.at), b: goneOf(e, beatS, D.approach) }));
  const p = { az: 0, el: 0 };
  const added = [];
  for (const c of picked) {
    acc += D.effects;
    const type = acc >= 1 ? 'bubble' : 'card';
    if (type === 'bubble') acc -= 1;
    const kind = type === 'bubble' ? KINDS[(kind0 + kindN++) % KINDS.length] : null;
    const a = c.t - PLAY.leadS, b = type === 'bubble' ? c.t + bubbleGo : cardEnd(c.n);
    const near = placed.filter((q) => q.a < b && q.b > a);
    let best = null, bestD = -1;
    for (let k = 0; k < DEAL.placeTries; k++) {
      spreadPlace(placeK + k, placeSeed, face, p);
      p.az = r1(p.az); p.el = r1(p.el);   // measured as it will be written
      let d = Infinity;
      for (const q of near) d = Math.min(d, Math.hypot(q.az - p.az, q.el - p.el));
      if (d > bestD) { bestD = d; best = { az: p.az, el: p.el, k }; }
      if (d >= SPREAD.gapDeg) break;
    }
    placeK += best.k + 1;
    if (bestD < SPREAD.gapDeg) {
      // the spread's points near here are all taken: the farthest point of an even 9 by 9 lattice over the box, else
      // the target is not added (two targets never land on each other)
      const box = spreadBox(face);
      for (let gx = 0; gx < 9; gx++) for (let gy = 0; gy < 9; gy++) {
        const q = { az: r1((gx / 4 - 1) * box.az), el: r1(box.lo + (gy / 8) * (box.hi - box.lo)) };
        let d = Infinity;
        for (const o of near) d = Math.min(d, Math.hypot(o.az - q.az, o.el - q.el));
        if (d > bestD) { bestD = d; best = { az: q.az, el: q.el, k: best.k }; }
      }
      if (bestD < SPREAD.gapDeg) continue;
    }
    const entry = { type, at: r4(a), popAt: r4(c.t), az: r1(best.az), el: r1(best.el), cards: [], extra: true };
    if (type === 'bubble') entry.kind = kind;
    if (type === 'card') {
      const edge = edgeOf(entry.az, entry.el);
      entry.cards.push({ cutAt: r4(travelEnd(beats, c.n, beatS, per, snares)), az: r1(edge.az), el: r1(edge.el) });
    } else if (kind === 'flash') {
      const centre = clamp(entry.az * 0.4, -PLAY.strikeAzDeg + 16, PLAY.strikeAzDeg - 16);
      let m0 = c.n + 1;
      while (m0 < beats.length && beats[m0] < c.t + PLAY.flightS - 1e-6) m0++;
      const land = landings(beats, m0, PLAY.flashCards, per, snares);
      for (let i = 0; i < PLAY.flashCards; i++) {
        const u = PLAY.flashCards === 1 ? 0 : (i / (PLAY.flashCards - 1)) * 2 - 1;
        const cutAt = i < land.length ? beats[land[i]] : c.t + PLAY.flightS + 2 * i * beatS;
        entry.cards.push({ cutAt: r4(cutAt), az: r1(centre + u * 15), el: r1(clamp(-4 + 3 * (1 - u * u), -10, 6)) });
      }
    }
    placed.push({ az: entry.az, el: entry.el, a, b: goneOf(entry, beatS, D.approach) });
    added.push(entry);
  }
  return [...plan, ...added].sort((x, y) => x.at - y.at);
}

/** A video with no beat analysis: the planner's own plan on the live beat (the easy one a level file would carry). */
export function livePlan({ grid, duration, id = 'live', face = FACE_DEFAULT }) {
  if (!grid || !(duration > 0)) return [];
  return makePlan({ grid, duration, id, face });
}

/** The id the additions and the live plan are seeded by: the level's id and what made it. */
export function dealIdOf(level, fallbackId = 'track') {
  if (!level) return String(fallbackId) + ':live';
  const from = level.handInfo && level.handInfo.from === 'track' ? ':track' : level.hand ? ':hand' : '';
  return String(level.id) + from;
}

/**
 * planToDeal({ level, mode, recording, difficulty, grid, face, runLen, id }) -> { plan, source }: what the sync lane
 * hands to cut.setPlan. A level with a beat analysis: its plan placed inward (placeInward), and in mode 'play' at a
 * harder difficulty (never while recording) dealPlan over its own beats, kicks and snares. A level with none (gridless)
 * or no level at all: once the live follower has a steady beat (grid.source 'analysis'), a harder difficulty deals the
 * level's plan (or the planner's own plan on that beat, livePlan) made denser on the live beats; otherwise the level's
 * placed plan, or null with no level (the play lane makes its own, as before). source: 'level' | 'live' | 'own'. Pure.
 */
export function planToDeal({ level = null, mode = 'play', recording = false, difficulty = 'easy', grid = null, face = FACE_DEFAULT, runLen = null, id = 'track' }) {
  const harder = mode === 'play' && !recording && difficulty !== 'easy' && !!DIFFICULTY[difficulty];
  const placed = level && Array.isArray(level.plan) ? placeInward(level.plan, face, spreadSeedOf(level, id)) : null;
  const dealId = dealIdOf(level, id);
  if (level && !level.gridless) {
    if (!harder || !placed || !placed.length || !level.grid) return { plan: placed, source: 'level' };
    const dur = isNum(level.duration) && level.duration > 0 ? level.duration : isNum(runLen) && runLen > 0 ? runLen : 3600;
    const beats = beatsOf(level.grid.beats ? level.grid : { ...level.grid, beats: null }, dur);
    const plan = dealPlan({ plan: placed, beats, per: level.grid.beatsPerBar || 4, onsets: level.onsets || null, sure: level.beat ? level.beat.sure : null,
      duration: isNum(level.duration) ? level.duration : null, difficulty, id: dealId, face });
    return { plan, source: 'level' };
  }
  const live = !!(grid && grid.source === 'analysis' && isNum(runLen) && runLen > 0);
  if (harder && live) {
    const base = placed && placed.length ? placed : livePlan({ grid, duration: runLen, id: dealId, face });
    if (!base.length) return { plan: placed, source: level ? 'level' : 'own' };
    const plan = dealPlan({ plan: base, beats: beatsOf(grid, runLen), per: grid.beatsPerBar || 4, duration: runLen, difficulty, id: dealId, face });
    return { plan, source: 'live' };
  }
  return { plan: placed, source: level ? 'level' : 'own' };
}

/**
 * What a dealt plan holds: { targets, added, bubbles, cards, kinds { subliminal, spiral, glitch, flash }, busiestBar
 * (the most targets ripening in one bar), peakAir (the most in the air at once), longestEmptyS (the longest stretch with
 * nothing in the air between the first appearing and the last gone) }. Pure.
 */
export function dealStats(plan, beats, per = 4, difficulty = 'easy') {
  const D = DIFFICULTY[difficulty] || DIFFICULTY.easy;
  const P = Array.isArray(plan) ? plan : [];
  const kinds = { subliminal: 0, spiral: 0, glitch: 0, flash: 0 };
  let bubbles = 0, cards = 0, added = 0;
  const beatS = beats && beats.length > 1 ? (beats[beats.length - 1] - beats[0]) / (beats.length - 1) : 0.5;
  const bars = new Map();
  const spans = [];
  for (const e of P) {
    if (e.type === 'card') cards++; else { bubbles++; if (e.kind in kinds) kinds[e.kind]++; }
    if (e.extra) added++;
    if (beats && beats.length) { const b = Math.floor(nearestIndex(beats, e.popAt) / per); bars.set(b, (bars.get(b) || 0) + 1); }
    spans.push([e.at, goneOf(e, beatS, D.approach)]);
  }
  spans.sort((a, b) => a[0] - b[0]);
  let longestEmptyS = 0, reach = spans.length ? spans[0][1] : 0;
  for (let i = 1; i < spans.length; i++) { if (spans[i][0] > reach) longestEmptyS = Math.max(longestEmptyS, spans[i][0] - reach); reach = Math.max(reach, spans[i][1]); }
  let peakAir = 0;
  for (const s of spans) { let n = 0; for (const q of spans) if (q[0] <= s[0] + 1e-9 && q[1] > s[0] + 1e-9) n++; peakAir = Math.max(peakAir, n); }
  return { targets: P.length, added, bubbles, cards, kinds, busiestBar: Math.max(0, ...bars.values()), peakAir, longestEmptyS: Math.round(longestEmptyS * 100) / 100 };
}

export { beatsOf };
