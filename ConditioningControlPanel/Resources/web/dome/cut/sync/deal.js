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
 *   dealPlan({ plan, beats, ... difficulty })  see PASS 25 below.
 *   livePlan({ grid, duration, id, face })  a video with no beat analysis: the
 *       planner's own plan on the live beat (makePlan), which dealPlan then
 *       makes denser by the same numbers.
 *   dealStats(plan, beats, per, difficulty)  what a dealt plan holds (the logs,
 *       the tests, the probe).
 *
 * PASS 25 (lane LEVELS; the owner after pass 24: "the levels need a lot more
 * targets and cards mostly - Lets slow down a bit the rate at which the targets
 * and bubbles fall down, and increase the number of targets on each level by a
 * lot - ideally we keep shooting the whole video, wihtout streatches where
 * nothing ahppens for more than 3 sec"). Every difficulty of mode 'play' is
 * dealt now, easy included (a recorded take and the theater modes still get the
 * level's own plan, placed):
 *   - THE LEVEL'S OWN ENTRIES are kept (times, types, kinds, places); a lone
 *     card's arrival at the edge moves to the slower float (PLAN.cardTravel*),
 *     when it still arrives before the video ends.
 *   - NEVER 3 S OF NOTHING (DEAL.holeS, under the rule's 3.0 s, since targets
 *     ripen on beats). First the holes are closed: the first target ripens
 *     between DEAL.firstS and DEAL.firstMaxS (it appears PLAY.leadS before, so
 *     the lead-in the play lane needs is DEAL.firstS - PLAY.leadS, about 0.8 s),
 *     every stretch between two ripening times longer than DEAL.holeS gets a
 *     target on the beat nearest its middle (a kick or a snare a little before
 *     a plain beat), and the last ripens within DEAL.holeS of the latest time a
 *     target can still be gone PLAN.tailS before the end (endLeadOf). These
 *     answer no other rule: not the bar's count, not the air, not the breath,
 *     not a beat the analyser was unsure of (the grid there is the plain one).
 *     The analysis' grid is carried on, on the plain beat, before its first
 *     and after its last beat, so an intro or an outro is dealt too.
 *   - A LOT MORE. Then targets are added until the plan is DIFFICULTY[d].targets
 *     times the level's own count: each ON A BEAT (a kick, then a snare, then a
 *     plain beat, then a beat the analyser was unsure of; the strongest first),
 *     never within a sixteenth of another, never more than perBar ripening in a
 *     bar, never more than inAir in the air at once, and (pass 20, THE BREATH)
 *     not in a bar that follows a full bar.
 *   - MOSTLY CARDS. At least DIFFICULTY[d].cards of all targets are lone cards;
 *     the added bubbles come round in their four kinds, a flash never within
 *     three bubbles of another flash.
 *   - TWO SPECIAL CARDS (core/variants.js): of the lone cards about DEAL.barred
 *     are 'barred' and DEAL.wild 'wild', seeded by the level and the
 *     difficulty, none in the first DEAL.specialFromBar bars, never two special
 *     cards ripening in one bar, a barred card never while more than half of
 *     inAir is flying. The `variant=` switch is honoured: off deals none, barred
 *     or wild deals every lone card so.
 *   Seeded by the level's id and the difficulty: the same plan on every run.
 * ==========================================================================*/

import { PLAY, DIFFICULTY } from '../core/contract.js';
import { PLAN, KINDS, KICK_NEAR_S, KICK_MIN, SNARE_NEAR_S, SNARE_MIN, SPREAD, FACE_DEFAULT,
  beatsOf, hitsOnBeats, spreadPlace, spreadBox, seeded, seedOf, edgeOf, travelEnd, landings, makePlan } from './plan.js';
import { VARIANTS, isLoneCard } from '../core/variants.js';
import { choreograph, choreoOf } from './choreo.js';   // pass 30 (lane CHOREO): the dealt plan's places, types and kinds by the song

export const DEAL = Object.freeze({
  unsteadyBars: 2,     // a run of this many bars of beats the analyser was not sure of: dealt last (pass 25: never a hole)
  placeTries: 64,      // how many points of the spread an added target may walk to find room
  // pass 25: never 3 s of nothing
  ruleS: 3.0,          // the owner's rule: never more than this between two ripening times
  holeS: 2.5,          // a stretch longer than this gets a target (under ruleS: targets ripen on beats)
  firstS: 1.2,         // the first target ripens no sooner than this into the video (it appears PLAY.leadS before)
  firstMaxS: 2.5,      // and no later than this
  perS: Object.freeze({ easy: 1.0, medium: 1.5, hard: 1.7 }),   // pass 25 (director): at least this many targets a second of the video, whatever the level's own plan holds
  // pass 25: the two special cards, shares of the lone cards
  barred: 0.12,
  barredMost: 0.16,    // pass 27 (FLIGHT): the most barred cards may be of the lone cards
  wild: 0.1,
  specialFromBar: 8,   // none in the first bars
  flashGap: 5,         // an added flash bubble never within this many bubbles of another flash (a flash holds three pictures in flight)
  lateTravel: Object.freeze({ beats: 7, s: 3.1 }),   // pass 27 (FLIGHT): the float of a card that closes a hole in the last seconds (pass 25's)
});

const clamp = (v, a, b) => (v < a ? a : v > b ? b : v);
const r1 = (v) => Math.round(v * 10) / 10;
const r4 = (v) => Math.round(v * 1e4) / 1e4;
const hasAim = (e) => !!(e && e.aim && Number.isFinite(Number(e.aim.az)) && Number.isFinite(Number(e.aim.el)));
const isNum = (v) => typeof v === 'number' && Number.isFinite(v);

/** Pass 25: the whole beats a bubble flies from its kick to the edge at a difficulty's pace (play/birth.js
 *  approachBeatsFor, the same rounding). */
export function flightBeatsOf(approach = 1) {
  const k = isNum(approach) && approach > 0 ? approach : 1;
  return Math.max(2, Math.round(PLAY.approachBeats * k));
}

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

/** When an entry has gone from the air: a bubble its flight to the edge at the difficulty's pace (whole beats, as the
 *  play lane flies it), a card its float, wait and dissolve. Pure. */
export function goneOf(e, beatS, approach = 1) {
  if (e.type === 'card') {
    const arrive = e.cards && e.cards[0] && isNum(e.cards[0].cutAt) ? e.cards[0].cutAt : e.popAt + Math.max(PLAN.cardTravelBeats * beatS, PLAN.cardTravelS);
    return arrive + PLAN.cardEdgeS;
  }
  return e.popAt + flightBeatsOf(approach) * beatS;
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

/**
 * Pass 25: the analysis' beats carried on, on the plain beat, before its first (whole bars, so the bars keep their
 * phase) and after its last, up to the video's end: { list, shift (the beats put in front) }. Pure.
 */
export function extendBeats(beats, beatS, per = 4, duration = null) {
  const shift = beats[0] > beatS * 0.5 ? Math.ceil(beats[0] / (per * beatS)) * per : 0;
  const list = [];
  for (let i = shift; i > 0; i--) list.push(r4(beats[0] - i * beatS));
  for (const b of beats) list.push(b);
  if (isNum(duration)) for (let t = beats[beats.length - 1] + beatS; t < duration - 1e-6 && list.length < beats.length + 4096; t += beatS) list.push(r4(t));
  return { list, shift };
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
 * Pass 25: the end card's own lead, the seconds before a video's end after which no target may ripen any more (the
 * slowest of a bubble's flight and a card's float, its wait, its dissolve and PLAN.tailS must still fit). The last
 * target ripens within DEAL.holeS of duration minus this. Pure.
 */
export function endLeadOf({ beats, per = 4, duration, difficulty = 'easy', snares = null }) {
  const D = DIFFICULTY[difficulty] || DIFFICULTY.easy;
  if (!Array.isArray(beats) || beats.length < 2 || !isNum(duration)) return null;
  const beatS = (beats[beats.length - 1] - beats[0]) / (beats.length - 1);
  const { list } = extendBeats(beats, beatS, per, duration);
  const flight = flightBeatsOf(D.approach) * beatS;
  for (let n = list.length - 1; n >= 0; n--) {
    const t = list[n];
    const end = Math.max(t + flight, travelEnd(list, n, beatS, per, snares) + PLAN.cardEdgeS);
    if (end <= duration - PLAN.tailS + 1e-6) return Math.round((duration - t) * 1000) / 1000;
  }
  return null;
}

/**
 * dealPlan({ plan, beats, per?, onsets?, sure?, duration?, difficulty, id?, face?, forced? }) -> the plan to deal.
 * plan: the plan in force (sorted by at); beats: every beat time the analysis (or the live beat) knows; onsets: { kick,
 * snare } [t, strength] lists; sure: the analyser's per-beat sureness; forced: the `variant=` switch (core/variants.js
 * forcedVariant). Pass 25: every difficulty deals (see the header).
 */
export function dealPlan({ plan, beats, per = 4, onsets = null, sure = null, duration = null, difficulty = 'easy', id = 'track', face = FACE_DEFAULT, breathe = true, breathAt = 0, forced = null }) {
  const D = DIFFICULTY[difficulty];
  if (!D || !Array.isArray(plan) || !Array.isArray(beats) || beats.length < 8) return plan;
  const beatS = (beats[beats.length - 1] - beats[0]) / (beats.length - 1);
  if (!(beatS > 0)) return plan;
  const dur = isNum(duration) && duration > 0 ? duration : beats[beats.length - 1] + beatS;
  const { list: G, shift } = extendBeats(beats, beatS, per, dur);
  const sixteenth = beatS / 4;
  const kick = hitsOnBeats(G, onsets && onsets.kick, KICK_NEAR_S);
  const snare = hitsOnBeats(G, onsets && onsets.snare, SNARE_NEAR_S);
  const snares = onsets && Array.isArray(onsets.snare) && onsets.snare.length ? snare : null;
  // the analyser's sureness on the carried grid: the beats it never heard are unsure; with no list every beat is sure
  const hasSure = Array.isArray(sure) || ArrayBuffer.isView(sure);
  const sureG = new Uint8Array(G.length);
  for (let n = 0; n < G.length; n++) { const k = n - shift; sureG[n] = k < 0 || k >= beats.length ? 0 : hasSure ? (sure[k] === 0 ? 0 : 1) : 1; }
  const unsteady = unsteadyBeats(sureG, G.length, per);
  const flight = flightBeatsOf(D.approach) * beatS;
  const lastEnd = dur - PLAN.tailS;
  const cardEnd = (n) => travelEnd(G, n, beatS, per, snares) + PLAN.cardEdgeS;
  // pass 27 (FLIGHT): a card closing a hole in the last seconds, where the longer float no longer fits, floats as it did
  // before (DEAL.lateTravel), on the first beat that far on
  const lateArrive = (n) => {
    let m = n + DEAL.lateTravel.beats;
    while (m < G.length && G[m] < G[n] + DEAL.lateTravel.s - 1e-6) m++;
    return m < G.length ? G[m] : G[n] + Math.max(DEAL.lateTravel.beats * beatS, DEAL.lateTravel.s);
  };
  const endOf = (n, t = G[n]) => Math.max(t + flight, cardEnd(n));   // t: the eighth after beat n rides that beat's card float
  const barOfN = (n) => Math.floor((n - shift) / per);
  const bar = (t) => barOfN(nearestIndex(G, t));

  // the level's own entries, a lone card's float slowed to today's travel when it still arrives in time
  const own = plan.map((e) => {
    if (!isLoneCard(e) || !isNum(Number(e.popAt)) || !Array.isArray(e.cards) || !e.cards[0] || !isNum(e.cards[0].cutAt)) return e;
    const c = travelEnd(G, nearestIndex(G, Number(e.popAt)), beatS, per, snares);
    if (!(c > e.cards[0].cutAt + 1e-6) || c + PLAN.cardEdgeS > dur - 1) return e;
    return { ...e, cards: [{ ...e.cards[0], cutAt: r4(c) }, ...e.cards.slice(1)] };
  }).filter((e) => !(isNum(duration) && duration > 0) || hasAim(e) || !isNum(Number(e.popAt)) || goneOf(e, beatS, D.approach) <= duration + 1e-6);
  // pass 31 (LEVELS): a level's own entry that cannot be gone before the video ends (a last card whose edge comes after
  // the end, a bubble whose flight outlasts it) is not dealt; his aimed ones always are

  // what is there already: its time, its bar, its span in the air
  const taken = [];        // popAt of every target, kept sorted on insert
  const barCount = new Map();
  const spans = [];
  const take = (t, span) => {
    let i = 0; while (i < taken.length && taken[i] < t) i++;
    taken.splice(i, 0, t);
    const b = bar(t); barCount.set(b, (barCount.get(b) || 0) + 1);
    spans.push(span);
  };
  for (const e of own) if (isNum(Number(e.popAt))) take(Number(e.popAt), [Number(e.at), goneOf(e, beatS, D.approach)]);
  const tooNear = (t) => taken.some((x) => Math.abs(x - t) < sixteenth - 1e-6);

  // the beats a target may be added on: kicks first, then snares, then the plain beats, then the unsure ones
  const rnd = seeded(seedOf('deal:' + id + ':' + difficulty));
  const cands = [];
  for (let n = 0; n < G.length; n++) {
    const t = G[n];
    if (t < DEAL.firstS - 1e-6 || t - PLAY.leadS < 0) continue;
    // pass 27 (FLIGHT): near the end a bubble's longer flight no longer fits but a card's float still does: such a beat
    // is dealt as a card (cardOnly), so the last seconds keep their targets
    // a card that only fits on the shorter float of before (late) may close a hole there and is never one of the added
    const late = cardEnd(n) > lastEnd + 1e-6 && lateArrive(n) + PLAN.cardEdgeS <= lastEnd + 1e-6;
    const cardFits = cardEnd(n) <= lastEnd + 1e-6 || late;
    const only = endOf(n) > lastEnd + 1e-6;
    if (only && !cardFits) continue;
    const rank = unsteady[n] ? 3 : kick[n] >= KICK_MIN ? 0 : snare[n] >= SNARE_MIN ? 1 : 2;
    const s = rank === 0 ? kick[n] : rank === 1 ? snare[n] : 0;
    cands.push({ n, t, rank, s, r: rnd(), cardOnly: only, late });
    // pass 25: the eighth after the beat, dealt last of all (a busy difficulty runs out of beats)
    const mid = n + 1 < G.length ? r4((t + G[n + 1]) / 2) : null;
    const midOnly = mid != null && endOf(n, mid) > lastEnd + 1e-6;
    if (mid != null && (!midOnly || cardFits)) cands.push({ n, t: mid, rank: 4, s: 0, r: rnd(), cardOnly: midOnly, late });
  }
  const byT = cands.slice();   // in time order
  const picked = [];
  const endPick = (c) => (c.late ? lateArrive(c.n) + PLAN.cardEdgeS : c.cardOnly ? cardEnd(c.n) : endOf(c.n, c.t));
  const pick = (c, hole) => { c.hole = hole; picked.push(c); take(c.t, [c.t - PLAY.leadS, endPick(c)]); };

  // 1. the holes (pass 25): the first, every stretch over DEAL.holeS, the last
  if (byT.length) {
    const hiPop = byT[byT.length - 1].t;
    const bestIn = (a, b, mid) => {
      let best = null, bestS = Infinity;
      for (const c of byT) {
        if (c.t < a - 1e-6) continue;
        if (c.t > b + 1e-6) break;
        if (c.picked || tooNear(c.t)) continue;
        const sc = Math.abs(c.t - mid) + 0.12 * beatS * c.rank;
        if (sc < bestS) { bestS = sc; best = c; }
      }
      return best;
    };
    const failed = new Set();
    for (let guard = 0; guard < 8000; guard++) {
      let win = null;
      if (!taken.length || taken[0] > DEAL.firstMaxS + 1e-6) {
        const b = Math.min(DEAL.firstMaxS, taken.length ? taken[0] - sixteenth : hiPop);
        win = [DEAL.firstS, b, (DEAL.firstS + b) / 2];
      } else {
        for (let i = 0; i + 1 < taken.length && !win; i++) {
          const a = taken[i], b = taken[i + 1];
          if (b - a > DEAL.holeS + 1e-6 && !failed.has(a) && a < hiPop + 1e-6) win = [a + sixteenth, b - sixteenth, (a + b) / 2, a];
        }
        const last = taken[taken.length - 1];
        if (!win && last < hiPop - DEAL.holeS - 1e-6 && !failed.has(last)) win = [last + sixteenth, hiPop, Math.max(last + DEAL.holeS * 0.6, hiPop - DEAL.holeS * 0.4), last];
      }
      if (!win) break;
      const c = bestIn(win[0], win[1], win[2]);
      if (!c) { if (win[3] == null) break; failed.add(win[3]); continue; }
      c.picked = true;
      pick(c, true);
    }
  }

  // 2. a lot more (the strongest beats first, within the bar, the air and the breath). fill() runs twice: once to learn
  // how many the air lets in (a busy difficulty stops at its cap), then for real, after 1b has chosen the barred cards
  // pass 25 (director): the count never falls under DEAL.perS a second of the video, so a level with a small plan of its
  // own (a catalogue track's hand level, a live plan) is as busy as an analysed one (the house plays those on the kit)
  const spanS = isNum(duration) && duration > 0 ? duration : 0;   // only a deal that knows the video's length
  const want = Math.max(Math.round(plan.length * D.targets), Math.round((DEAL.perS[difficulty] || 0) * spanS)) - plan.length;
  const half = Math.floor(D.inAir / 2);
  const reserved = [];   // { t: when it appears, n: how many fly then besides it }
  const crowds = (a, z) => reserved.some((r) => a <= r.t + 1e-9 && z > r.t + 1e-9 && r.n + 1 > half);
  cands.sort((a, b) => a.rank - b.rank || b.s - a.s || a.r - b.r);
  const full = breathAt > 0 ? breathAt : D.perBar;   // a full bar: perBar targets (breathAt: another count, for a probe)
  const fill = () => {
    const addedIn = new Map();   // pass 20 (lane ROOM): added targets per bar, for the breath after a full bar
    for (const c of cands) {
      if (picked.length >= want) break;
      if (c.picked || c.late || tooNear(c.t)) continue;
      const b = barOfN(c.n);
      if ((barCount.get(b) || 0) >= D.perBar) continue;
      // pass 20 (lane ROOM, the owner's "an empty bar after every busy peak"): a bar that follows a full bar gets none of
      // the added targets, and a pick that would fill its bar is refused when the bar after it already has added ones
      if (breathe && ((barCount.get(b - 1) || 0) >= full || ((barCount.get(b) || 0) + 1 >= full && (addedIn.get(b + 1) || 0) > 0))) continue;
      const a = c.t - PLAY.leadS, z = endPick(c);
      if (peakWith(spans, a, z) > D.inAir) continue;
      if (reserved.length && crowds(a, z)) continue;
      c.picked = true;
      pick(c, false);
      for (const r of reserved) if (a <= r.t + 1e-9 && z > r.t + 1e-9) r.n++;
      addedIn.set(b, (addedIn.get(b) || 0) + 1);
    }
  };
  const fromT = G[Math.min(G.length - 1, shift + DEAL.specialFromBar * per)] - 1e-6;
  if (forced == null) {
    // the dry run, then everything it added taken back
    const keep = { taken: taken.slice(), bars: new Map(barCount), spans: spans.slice(), picked: picked.length };
    fill();
    const total = taken.length;
    for (let i = keep.picked; i < picked.length; i++) picked[i].picked = false;
    picked.length = keep.picked;
    taken.length = 0; taken.push(...keep.taken);
    spans.length = 0; spans.push(...keep.spans);
    barCount.clear(); for (const [k, v] of keep.bars) barCount.set(k, v);
    // 1b. the barred cards among the level's own lone cards, chosen before the field fills (a barred card takes three
    // hits: never while more than half the air's cap is flying, so the targets added next keep that room)
    const quota = Math.round(DEAL.barred * D.cards * total);
    const pool = [];
    for (let i = 0; i < own.length; i++) if (isLoneCard(own[i]) && Number(own[i].popAt) >= fromT) pool.push(i);
    const rate = pool.length ? Math.min(1, quota / pool.length) : 0;
    const bars = new Set();
    let acc = 0.5;
    for (const i of pool) {
      acc += rate;
      if (acc < 1) continue;
      const e = own[i], b = bar(Number(e.popAt));
      if (bars.has(b)) continue;
      let fly = -1;   // itself excluded
      for (const s of spans) if (s[0] <= e.at + 1e-9 && s[1] > e.at + 1e-9) fly++;
      if (fly > half) continue;
      own[i] = { ...e, variant: 'barred' };
      acc -= 1; bars.add(b);
      reserved.push({ t: Number(e.at), n: fly });
    }
  }
  fill();
  picked.sort((a, b) => a.t - b.t);

  // 3. the types: at least D.cards of all targets lone cards, the added bubbles spread evenly
  const ownCards = own.filter(isLoneCard).length;
  const placeSeed = seedOf('spread:deal:' + id + ':' + difficulty);
  const placed0 = own.filter((e) => isNum(e.az) && isNum(e.el)).map((e) => ({ az: hasAim(e) ? Number(e.aim.az) : e.az, el: hasAim(e) ? Number(e.aim.el) : e.el, a: Number(e.at), b: goneOf(e, beatS, D.approach) }));
  const p = { az: 0, el: 0 };
  // pass 27 (FLIGHT): the share of bubbles among the picks is a first guess; picks with no room are not added (more of
  // them now that targets fly longer), so when the cards fall under D.cards of what was added the types are dealt again
  // with fewer bubbles (at most three times)
  const typeAll = () => {
    const addCards = Math.min(picked.length, Math.max(0, Math.ceil(D.cards * (own.length + picked.length) - 1e-9) - ownCards));
    let share = picked.length ? (picked.length - addCards) / picked.length : 0;
    let out = assignTypes(share);
    for (let round = 0; round < 3 && out.length; round++) {
      const A = out.length, cardsNow = ownCards + out.filter((e) => e.type === 'card').length;
      if (cardsNow >= D.cards * (own.length + A) - 1e-9) break;
      const s = 1 - (D.cards * (own.length + A) - ownCards) / A - 0.01;
      share = clamp(Math.min(s, share - 0.01), 0, 1);
      out = assignTypes(share);
    }
    return out;
  };
  const added = typeAll();
  function assignTypes(share) {
  let acc = 0.5 - 1e-9;
  const placed = placed0.slice();
  const added = [];
  let placeK = 0;
  for (const c of picked) {
    const acc0 = acc;
    acc += share;
    // pass 27 (FLIGHT): a beat only a card fits keeps the bubble owed for the next pick
    const type = acc >= 1 && !c.cardOnly ? 'bubble' : 'card';
    if (type === 'bubble') acc -= 1;
    const a = c.t - PLAY.leadS, b = type === 'bubble' ? c.t + flight : c.late ? lateArrive(c.n) + PLAN.cardEdgeS : cardEnd(c.n);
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
      // the spread's points near here are all taken: the farthest point of an even 9 by 9 lattice over the box; a hole's
      // target is placed there anyway, any other is not added (two targets never land on each other)
      const box = spreadBox(face);
      for (let gx = 0; gx < 9; gx++) for (let gy = 0; gy < 9; gy++) {
        const q = { az: r1((gx / 4 - 1) * box.az), el: r1(box.lo + (gy / 8) * (box.hi - box.lo)) };
        let d = Infinity;
        for (const o of near) d = Math.min(d, Math.hypot(o.az - q.az, o.el - q.el));
        if (d > bestD) { bestD = d; best = { az: q.az, el: q.el, k: best.k }; }
      }
      // pass 27 (FLIGHT): a pick with no room is not added and its type goes to the next pick, so the longer flights
      // (more in the air, more picks without room) never tilt the share of cards
      if (bestD < SPREAD.gapDeg && !c.hole) { acc = acc0; continue; }
    }
    const entry = { type, at: r4(a), popAt: r4(c.t), az: r1(best.az), el: r1(best.el), cards: [], extra: true };
    if (c.hole) entry.hole = true;
    if (type === 'card') {
      const edge = edgeOf(entry.az, entry.el);
      entry.cards.push({ cutAt: r4(c.late ? lateArrive(c.n) : travelEnd(G, c.n, beatS, per, snares)), az: r1(edge.az), el: r1(edge.el) });
    }
    Object.defineProperty(entry, 'n', { value: c.n, enumerable: false });   // its beat, for a flash's cards (never written)
    placed.push({ az: entry.az, el: entry.el, a, b: goneOf(entry, beatS, D.approach) });
    added.push(entry);
  }
  return added;
  }
  const out = [...own, ...added].sort((x, y) => x.at - y.at || x.popAt - y.popAt);

  // 4. the special cards (core/variants.js)
  if (forced !== 'off') {
    const rv = seeded(seedOf('variant:' + id + ':' + difficulty));
    const lone = [];
    for (let i = 0; i < out.length; i++) if (isLoneCard(out[i])) lone.push(i);
    const mark = (i, v) => { out[i] = out[i].extra ? Object.assign(out[i], { variant: v }) : { ...out[i], variant: v }; };
    if (forced && VARIANTS.includes(forced)) for (const i of lone) mark(i, forced);
    else if (lone.length) {
      const goneAll = out.map((e) => goneOf(e, beatS, D.approach));
      const gone = new Set();   // added targets taken back to make room for a barred card
      const openAt = (i) => { const t = out[i].at, l = []; for (let j = 0; j < out.length; j++) if (j !== i && !gone.has(j) && out[j].at <= t + 1e-9 && goneAll[j] > t + 1e-9) l.push(j); return l; };
      const from = G[Math.min(G.length - 1, shift + DEAL.specialFromBar * per)] - 1e-6;
      const ok = lone.filter((i) => out[i].popAt >= from);
      const k = ok.length ? lone.length / ok.length : 1;   // the shares are of all lone cards
      const bars = new Set();
      for (const i of ok) if (out[i].variant === 'barred') bars.add(bar(out[i].popAt));   // the ones chosen in 1b
      let accB = 0.5, accW = 0.25;
      for (const i of ok) {
        if (gone.has(i)) continue;
        accB = Math.min(1.5, accB + DEAL.barred * k);
        accW = Math.min(1.5, accW + DEAL.wild * k);
        if (out[i].variant === 'barred') { accB -= 1; continue; }
        const r = rv();
        const b = bar(out[i].popAt);
        if (bars.has(b)) continue;
        if (accB >= 1 && r < 0.85) {
          // a barred card takes three hits: never while more than half the air's cap is flying. Added targets (not a
          // hole's, not the level's own, not a special one) in the air as it appears are taken back to make the room,
          // bubbles first, the latest first
          const open = openAt(i);
          const spare = open.filter((j) => out[j].extra && !out[j].hole && !out[j].variant)
            .sort((x, y) => (out[x].type === 'card') - (out[y].type === 'card') || out[y].at - out[x].at);
          if (open.length - spare.length <= half) {
            for (let m = 0; open.length - m > half; m++) gone.add(spare[m]);
            mark(i, 'barred'); accB -= 1; bars.add(b);
            continue;
          }
        }
        if (accW >= 1 && r < 0.85) { mark(i, 'wild'); accW -= 1; bars.add(b); }
      }
      if (gone.size) { const keep = out.filter((_, j) => !gone.has(j)); out.length = 0; out.push(...keep); }
      // pass 27 (FLIGHT): the barred cards of 1b were counted on picks that did not all find room once targets flew
      // longer, so the share can run over: never more than DEAL.barredMost of the lone cards, the extra ones (evenly
      // over the level) left plain
      const bi = [];
      let loneN = 0;
      for (let i = 0; i < out.length; i++) if (isLoneCard(out[i])) { loneN++; if (out[i].variant === 'barred') bi.push(i); }
      const over = bi.length - Math.floor(DEAL.barredMost * loneN);
      if (over > 0) {
        const step = bi.length / over;
        for (let m = 0; m < over; m++) {
          const i = bi[Math.min(bi.length - 1, Math.floor(m * step + step / 2))];
          const e = { ...out[i] };
          delete e.variant;
          if (out[i].extra) Object.defineProperty(e, 'n', { value: out[i].n, enumerable: false });
          out[i] = e;
        }
      }
    }
  }
  // 5. the added bubbles' kinds in turn, a flash never within DEAL.flashGap bubbles of another
  const bubbles = out.filter((e) => e.type !== 'card');
  let kindN = Math.floor(rnd() * KINDS.length);
  for (let i = 0; i < bubbles.length; i++) {
    const e = bubbles[i];
    if (!e.extra) continue;
    const near = (k) => {
      for (let j = Math.max(0, i - DEAL.flashGap); j <= Math.min(bubbles.length - 1, i + DEAL.flashGap); j++) if (j !== i && bubbles[j].kind === k && (j < i || !bubbles[j].extra)) return true;
      return false;
    };
    let kind = KINDS[kindN % KINDS.length];
    for (let tries = 0; tries < KINDS.length && ((kind === 'flash' && near('flash')) || (i > 0 && bubbles[i - 1].kind === kind)); tries++) kind = KINDS[++kindN % KINDS.length];
    if (kind === 'flash' && near('flash')) kind = KINDS[(KINDS.indexOf('flash') + 1) % KINDS.length];
    kindN++;
    e.kind = kind;
    if (kind === 'flash') {
      const n = e.n, t = e.popAt;
      const centre = clamp(e.az * 0.4, -PLAY.strikeAzDeg + 16, PLAY.strikeAzDeg - 16);
      let m0 = n + 1;
      while (m0 < G.length && G[m0] < t + PLAY.flightS - 1e-6) m0++;
      const land = landings(G, m0, PLAY.flashCards, per, snares);
      for (let k = 0; k < PLAY.flashCards; k++) {
        const u = PLAY.flashCards === 1 ? 0 : (k / (PLAY.flashCards - 1)) * 2 - 1;
        const cutAt = k < land.length ? G[land[k]] : t + PLAY.flightS + 2 * k * beatS;
        e.cards.push({ cutAt: r4(cutAt), az: r1(centre + u * 15), el: r1(clamp(-4 + 3 * (1 - u * u), -10, 6)) });
      }
    }
  }

  return out;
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
 * planToDeal({ level, mode, recording, difficulty, grid, face, runLen, id, forced }) -> { plan, source }: what the sync
 * lane hands to cut.setPlan. A level with a beat analysis: its plan placed inward (placeInward), and in mode 'play'
 * (never while recording) dealPlan over its own beats, kicks and snares at the difficulty in force (pass 25: easy too).
 * A level with none (gridless) or no level at all: once the live follower has a steady beat (grid.source 'analysis'),
 * mode 'play' deals the level's plan (or the planner's own plan on that beat, livePlan) on the live beats; otherwise
 * the level's placed plan, or null with no level (the play lane makes its own, as before). forced: the `variant=`
 * switch. source: 'level' | 'live' | 'own'. Pure.
 * Pass 30 (lane CHOREO): every dealt plan (a level's, a catalogue track's hand level over its analysis, a live one) is
 * then choreographed by the song (sync/choreo.js): its times stay, its places, types, kinds and special cards follow the
 * phrases, their motifs and the sections. choreo: 'off' keeps the pass 29 deal as it is; null reads the address knob
 * choreo= of the page (choreoOf), so the knob reaches every caller.
 */
export function planToDeal({ level = null, mode = 'play', recording = false, difficulty = 'easy', grid = null, face = FACE_DEFAULT, runLen = null, id = 'track', forced = null, choreo = null }) {
  const dealt = mode === 'play' && !recording && !!DIFFICULTY[difficulty];
  const placed = level && Array.isArray(level.plan) ? placeInward(level.plan, face, spreadSeedOf(level, id)) : null;
  const dealId = dealIdOf(level, id);
  const knob = choreo != null ? choreoOf('?choreo=' + choreo) : choreoOf(typeof location !== 'undefined' && location ? location.search : '');
  const dance = (plan, g, beats, dur) => (knob === 'off' ? plan
    : choreograph({ level, plan, grid: g, beats, per: (g && g.beatsPerBar) || 4, duration: dur, difficulty, id: dealId, face, seed: seedOf('choreo:' + dealId + ':' + difficulty), forced }));
  if (level && !level.gridless) {
    if (!dealt || !placed || !level.grid) return { plan: placed, source: 'level' };
    const dur = isNum(level.duration) && level.duration > 0 ? level.duration : isNum(runLen) && runLen > 0 ? runLen : 3600;
    const beats = beatsOf(level.grid.beats ? level.grid : { ...level.grid, beats: null }, dur);
    const plan = dealPlan({ plan: placed, beats, per: level.grid.beatsPerBar || 4, onsets: level.onsets || null, sure: level.beat ? level.beat.sure : null,
      duration: dur, difficulty, id: dealId, face, forced });
    return { plan: dance(plan, level.grid, beats, dur), source: 'level' };
  }
  const live = !!(grid && grid.source === 'analysis' && isNum(runLen) && runLen > 0);
  if (dealt && live) {
    const base = placed && placed.length ? placed : livePlan({ grid, duration: runLen, id: dealId, face });
    if (!base.length) return { plan: placed, source: level ? 'level' : 'own' };
    const beats = beatsOf(grid, runLen);
    const plan = dealPlan({ plan: base, beats, per: grid.beatsPerBar || 4, duration: runLen, difficulty, id: dealId, face, forced });
    return { plan: dance(plan, grid, beats, runLen), source: 'live' };
  }
  return { plan: placed, source: level ? 'level' : 'own' };
}

/**
 * What a dealt plan holds: { targets, added, holes (added to close a stretch), bubbles, cards, kinds { subliminal,
 * spiral, glitch, flash }, barred, wild, busiestBar (the most targets ripening in one bar), peakAir (the most in the air
 * at once), longestEmptyS (the longest stretch with nothing in the air between the first appearing and the last gone),
 * longestGapS (the longest stretch between two neighbouring ripening times), firstPopS, lastPopS }. Pure.
 */
export function dealStats(plan, beats, per = 4, difficulty = 'easy') {
  const D = DIFFICULTY[difficulty] || DIFFICULTY.easy;
  const P = Array.isArray(plan) ? plan : [];
  const kinds = { subliminal: 0, spiral: 0, glitch: 0, flash: 0 };
  let bubbles = 0, cards = 0, added = 0, holes = 0, barred = 0, wild = 0;
  const beatS = beats && beats.length > 1 ? (beats[beats.length - 1] - beats[0]) / (beats.length - 1) : 0.5;
  const bars = new Map();
  const spans = [];
  for (const e of P) {
    if (e.type === 'card') cards++; else { bubbles++; if (e.kind in kinds) kinds[e.kind]++; }
    if (e.extra) added++;
    if (e.hole) holes++;
    if (e.variant === 'barred') barred++; else if (e.variant === 'wild') wild++;
    if (beats && beats.length) { const b = Math.floor(nearestIndex(beats, e.popAt) / per); bars.set(b, (bars.get(b) || 0) + 1); }
    spans.push([e.at, goneOf(e, beatS, D.approach)]);
  }
  spans.sort((a, b) => a[0] - b[0]);
  let longestEmptyS = 0, reach = spans.length ? spans[0][1] : 0;
  for (let i = 1; i < spans.length; i++) { if (spans[i][0] > reach) longestEmptyS = Math.max(longestEmptyS, spans[i][0] - reach); reach = Math.max(reach, spans[i][1]); }
  let peakAir = 0;
  for (const s of spans) { let n = 0; for (const q of spans) if (q[0] <= s[0] + 1e-9 && q[1] > s[0] + 1e-9) n++; peakAir = Math.max(peakAir, n); }
  const pops = P.map((e) => e.popAt).sort((a, b) => a - b);
  let longestGapS = 0;
  for (let i = 1; i < pops.length; i++) longestGapS = Math.max(longestGapS, pops[i] - pops[i - 1]);
  return { targets: P.length, added, holes, bubbles, cards, kinds, barred, wild, busiestBar: Math.max(0, ...bars.values()), peakAir,
    longestEmptyS: Math.round(longestEmptyS * 100) / 100, longestGapS: Math.round(longestGapS * 100) / 100,
    firstPopS: pops.length ? pops[0] : null, lastPopS: pops.length ? pops[pops.length - 1] : null };
}

export { beatsOf };
