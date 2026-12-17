/* ============================================================================
 * dome/cut/play/rules.js - the PLAY lane's numbers and pure maths (round 4,
 * lane SHOOT: the shooter). No three.js and no DOM, so the node tests
 * (dome/cut/tests/play-*.test.mjs) import it bare.
 *
 * The owner, wearing the headset: "lets make it a shooter ... they should be
 * shootable at any moment (when far away or close or traveling)", and "you
 * can shoot things at any time, tho in synch with the beat gives a bonus and a
 * perfect (little text on where we hit, fading soon)". So everything here is
 * about a shot along a hand's aim: which target it takes (a generous cone,
 * wider for far targets, the nearest thing on the aim wins), how a target
 * ripens on its kick (it swells in from nothing over PLAY.leadS and is at its
 * fullest, with a ring closing onto it, exactly on the kick), what a hit pays
 * (double on the beat), the small PERFECT that rises from the hit point and
 * fades within about half a second, and the ghost's choice of when to shoot.
 * There is no window anywhere in this file: what is in the air can be hit.
 *
 * Every point here is in the play FIELD (the contract's space: metres, origin
 * at the seated eye, -Z straight ahead, +Y up). Angles are degrees about
 * straight ahead, +az to the right, +el up, as the contract's plan carries them.
 * ==========================================================================*/

import { PLAY, ONBEAT_S, beatTime, beatCount } from '../core/contract.js';
// round 6 (lane TUNE): the one spread over the video's face, shared with the level maker and the take lane (pure)
import { FACE_DEFAULT, FACE_LIMIT, spreadPlace } from '../sync/plan.js';
// pass 15 (lane JUICE): the one feel table (the shot, the hit, the jolt, the hand) the juice numbers below come from
import { FEEL } from './shotFx.js';

const DEG = Math.PI / 180;
export const clamp = (v, a, b) => (v < a ? a : v > b ? b : v);
export const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : (v === v ? v : 0));
const smooth = (x) => { const u = clamp01(x); return u * u * (3 - 2 * u); };

// ---------------------------------------------------------------- the score
/**
 * Every hit scores: a bubble SCORE.bubble, a card SCORE.card, a word SCORE.word. A hit that cut.judge puts on the beat
 * is multiplied by beatMul (the PERFECT), and the streak adds a little to every hit. A shot that hits nothing, and
 * anything nobody shot, changes nothing at all.
 */
export const SCORE = Object.freeze({ bubble: 15, card: 20, word: 30, beatMul: 2, comboStep: 2, comboCap: 25 });
const BASE = { pop: SCORE.bubble, cut: SCORE.card, word: SCORE.word };
/**
 * Pass 25 (lane TARGETS): the special cards pay more (owner: "they also get more points for special targets"). A
 * barred card pays a plain card's points for EACH bar (barredBar times a card a hit, so three cards in all, and each
 * bar is a hit for the streak); a wild card pays `wild` times a card. Both ride the multiplier like any hit.
 */
export const SPECIAL = Object.freeze({ barredBar: 1, wild: 2.5 });
/** What one hit on a card of that variant is worth, as a multiple of a plain card's hit. */
export function specialMul(variant) { return variant === 'wild' ? SPECIAL.wild : variant === 'barred' ? SPECIAL.barredBar : 1; }

/** The points one hit earns. kind 'pop' (a bubble) | 'cut' (a card) | 'word'; combo is the combo after the hit. */
export function pointsFor(kind, onBeat, combo) {
  const base = BASE[kind] || 0;
  if (!base) return 0;
  return base * (onBeat ? SCORE.beatMul : 1) + SCORE.comboStep * Math.min(SCORE.comboCap, Math.max(0, combo | 0));
}

/**
 * Book a hit into the contract's score object (in place) and answer the points earned. Every hit adds one to the
 * combo and counts itself (pops, cuts or words); anything else (a miss, a target that left) changes nothing.
 */
export function bookHit(score, kind, onBeat) {
  if (!BASE[kind]) return 0;
  score.combo++;
  if (kind === 'pop') score.pops++;
  else if (kind === 'cut') score.cuts++;
  else score.words = (score.words | 0) + 1;
  if (score.combo > score.best) score.best = score.combo;
  const p = pointsFor(kind, onBeat, score.combo);
  score.score += p;
  return p;
}

/**
 * The combo never snaps to zero. It counts hits in a row; after COMBO.holdS seconds in which targets were in the air
 * and none was hit it eases down by one every COMBO.stepS seconds. base is the combo at the last hit, idleS the seconds
 * counted since (only while something is in the air, so a quiet break in the song costs nothing).
 */
export const COMBO = Object.freeze({ holdS: 4, stepS: 1.5 });
export function comboEased(base, idleS) {
  const b = Math.max(0, base | 0);
  if (!(idleS > COMBO.holdS)) return b;
  return Math.max(0, b - (Math.floor((idleS - COMBO.holdS) / COMBO.stepS) + 1));
}

// ---------------------------------------------------------------- ripening on the kick
/**
 * How a target looks at time t when it appeared at `at` and ripens on the kick `popAt`: it swells in from nothing
 * over the lead (eased, so it reads as arriving, not as popping in), and is at its fullest exactly on the kick, where
 * a ring that closed onto it from RIPEN.ringFrom times its size touches its edge and flashes. After the kick it lives
 * on at full size, the ring gone and a short afterglow fading. Writes and answers out = { scale, bright, ring, ringA,
 * ripe } (ripe 0..1 through the lead, 1 from the kick on). There is no "not yet": a target at scale 0.01 in its first
 * frame is in the air and can be shot (the aim never reads the drawn size alone, see aimR).
 */
export const RIPEN = Object.freeze({ ringFrom: 2.6, ringW: 0.008, glowS: 0.35, start: 0.06 });
export function ripen(t, at, popAt, out = { scale: 1, bright: 1, ring: 1, ringA: 0, ripe: 0 }) {
  const lead = Math.max(1e-3, popAt - at);
  const u = clamp01((t - at) / lead);
  const s = smooth(u);
  out.ripe = u;
  if (u < 1) {
    out.scale = RIPEN.start + (1 - RIPEN.start) * s;
    out.ring = 1 + (RIPEN.ringFrom - 1) * (1 - u) * (1 - u);
    out.ringA = 0.15 + 0.75 * s;
    out.bright = 0.8 + 0.5 * s * s;
    return out;
  }
  const after = t - popAt;
  const g = after < RIPEN.glowS ? 1 - after / RIPEN.glowS : 0;
  out.scale = 1 + 0.06 * g * g;
  out.ring = 1 + 0.25 * (1 - g);
  out.ringA = 0.9 * g * g;
  out.bright = 1 + 0.35 * g;
  return out;
}

/** A bubble's last moment: it lives PLAY.bubbleLifeBeats beats from its kick (beatS the beat's length). */
export function bubbleEnd(popAt, beatS) { return popAt + PLAY.bubbleLifeBeats * Math.max(0.2, beatS || 0.6); }
/** How a bubble fades out over its last LEAVE.bubbleS (1 until then, 0 at its end). */
export const LEAVE = Object.freeze({ bubbleS: 0.6 });
export function leaveFade(t, end, span = LEAVE.bubbleS) { return clamp01((end - t) / Math.max(1e-3, span)); }

// ---------------------------------------------------------------- places
/** A direction (az, el in degrees) and a distance to a field point { x, y, z }. */
export function pointAt(azDeg, elDeg, dist, out = { x: 0, y: 0, z: 0 }) {
  const a = azDeg * DEG, e = elDeg * DEG, ce = Math.cos(e);
  out.x = dist * ce * Math.sin(a); out.y = dist * Math.sin(e); out.z = -dist * ce * Math.cos(a);
  return out;
}

/** Where a bubble (or a lone card) appears: out at PLAY.farDist, further the further it sits from the middle. */
export function bubbleDist(azDeg, elDeg) {
  const k = clamp01((Math.abs(azDeg) / PLAY.spawnAzDeg + Math.abs(elDeg - 10) / 30) / 2);
  return PLAY.farDist[0] + (PLAY.farDist[1] - PLAY.farDist[0]) * (0.35 + 0.65 * k);
}
/** A card's edge distance (where it arrives and dissolves): arm's length, a touch nearer low down. */
export function strikeDist(elDeg) {
  const k = clamp01((elDeg - PLAY.strikeElDeg[0]) / (PLAY.strikeElDeg[1] - PLAY.strikeElDeg[0]));
  return PLAY.strikeDist[0] + (PLAY.strikeDist[1] - PLAY.strikeDist[0]) * (0.25 + 0.4 * k);
}
/**
 * Where a lone card that appeared at (az, el) far out arrives at the edge: drawn in toward the middle of the view and
 * a little low, so it floats at the player and never past the side of the head.
 */
export function edgeOf(azDeg, elDeg, out = { az: 0, el: 0 }) {
  out.az = clamp(azDeg * 0.45, -PLAY.strikeAzDeg + 6, PLAY.strikeAzDeg - 6);
  out.el = clamp(-3 + (elDeg - 8) * 0.3, -10, 6);
  return out;
}

// ---------------------------------------------------------------- round 5: the approach, and power
/**
 * The owner after playing the shooter: "bubbles should come toward us and be poppable throughout, the later we pop
 * them, the less time we got when things spown or the longer the effect and stronger lasts". A bubble appears far
 * out (PLAY.farDist, or its hand-made aim) PLAY.leadS before its kick and from that frame comes straight at the
 * player, to the same edge the cards use (edgeOf, strikeDist), reaching it PLAY.approachBeats beats after its kick.
 * Its body shrinks from its far radius to APPROACH.edgeR on the way, so to the eye it grows all the way (its radius
 * over its distance rises from about 5 degrees far out to about 16 at the edge) without filling the view. Its ring
 * still closes on the kick, so the natural shot is still on the beat. bobM: the gentle float it had, eased away as
 * it nears.
 */
export const APPROACH = Object.freeze({ edgeR: 0.19, bobM: 0.025, bobNear: 0.3 });

/**
 * When a bubble that ripens on popAt reaches the edge: the beat PLAY.approachBeats after the beat nearest its kick (so
 * a hand-made kick a little off the grid still meets the edge on a beat), else that many beat lengths on. Never
 * sooner than half that many beats after the kick.
 */
export function approachEnd(grid, popAt, beats = PLAY.approachBeats) {
  // round 10 (lane BIRTH): beats is the difficulty's flight (birth.js approachBeatsFor, a whole number); easy is today's
  const nb = Number.isFinite(beats) && beats > 0 ? Math.round(beats) : PLAY.approachBeats;
  const step = 60 / ((grid && grid.bpm) || 100);
  const want = popAt + nb * step;
  if (!grid) return want;
  const c = beatCount(grid, popAt);
  const prev = c > 0 ? beatTime(grid, c - 1) : null, next = beatTime(grid, c);
  const near = prev == null ? c : next == null ? c - 1 : (popAt - prev <= next - popAt ? c - 1 : c);
  const b = beatTime(grid, near + nb);
  const t = b == null ? want : b;
  return Math.max(t, popAt + 0.5 * nb * step);
}

/** POWER 0..1: how far along its way a bubble that appeared at `at` and meets the edge at edgeAt is at t (its share of
 *  the way's TIME, so the later it pops the more it costs; round 8 moves it along the way by approachShare). */
export function powerAt(t, at, edgeAt) { return clamp01((t - at) / Math.max(1e-3, edgeAt - at)); }

/**
 * ROUND 8, lane FAR (the owner, after playing round 7: "the bubbles always drop the images to close to us, and we got
 * not much time to pop them, lets have the bubbles star more far away"). Two changes to the approach above:
 *   - A bubble starts at the video's own face (farStart): as far out as the room honestly allows, its whole ball just
 *     in front of the picture's sphere (the heart, sync/heart.js, 5 m, or 4.4 m with screen=near), so it reads as
 *     coming out of the picture and is never behind it or fighting its depth. FAR.swell covers the ripening's swell
 *     and the beat's breath, FAR.gapM the rest.
 *   - It stays far for longer (approachShare): its share of the DISTANCE is 1 - (1 - u^p)^2 of its share of the time
 *     u, so it hangs far out most of its flight (the far half of the way holds about three quarters of the time), comes
 *     in toward the end, and settles into the edge instead of striking it.
 */
export const FAR = Object.freeze({ gapM: 0.1, swell: 1.16, p: 4, heartR: 5 });
/** How far out a bubble of far radius r0 starts: just in front of the picture's face at heartR metres. */
export function farStart(r0, heartR = FAR.heartR) {
  const R = Number(heartR) > 1 ? Number(heartR) : FAR.heartR;
  return R - FAR.gapM - FAR.swell * Math.max(0, Number(r0) || 0);
}
/** The share of its way's DISTANCE a bubble has come at the share u of its way's time (0 far out, 1 at the edge). */
export function approachShare(u) { const v = Math.pow(clamp01(u), FAR.p); return 1 - (1 - v) * (1 - v); }

/** A bubble's radius (metres) at its way's share e (of the distance), from its far radius rFar down to APPROACH.edgeR. */
export function approachR(rFar, e) { const u = clamp01(e); return rFar + (APPROACH.edgeR - rFar) * u; }

/**
 * Where a bubble is at its way's share e (of the distance): on the straight line from `from` (far out) to `to` (the
 * edge), with its float (bob, -1..1 times APPROACH.bobM) fading toward the edge. Round 8: the float is square to the
 * line of sight (up, as the eye sees it), so it never moves the bubble nearer or farther. Writes out { x, y, z }.
 */
export function approachAt(out, from, to, e, bob = 0) {
  const u = clamp01(e);
  const x = from.x + (to.x - from.x) * u, y = from.y + (to.y - from.y) * u, z = from.z + (to.z - from.z) * u;
  const k = APPROACH.bobM * bob * (1 - (1 - APPROACH.bobNear) * u);
  // up, less its share along the line of sight from the eye (the field's origin)
  const L = Math.hypot(x, y, z) || 1, ny = y / L;
  let ux = -ny * (x / L), uy = 1 - ny * ny, uz = -ny * (z / L);
  const ul = Math.hypot(ux, uy, uz) || 1; ux /= ul; uy /= ul; uz /= ul;
  out.x = x + ux * k; out.y = y + uy * k; out.z = z + uz * k;
  return out;
}

/**
 * What POWER costs (the owner: "the longer the effect and stronger lasts"). strength: the share of today's strength an
 * effect plays at, PLAY.powerFloor for a bubble shot the frame it appears, 1 (today's) at the edge. length: the share
 * of today's length, never under PLAY.powerFloor of its full self, and a little more than today at the edge
 * (POWER.fullLen).
 */
export const POWER = Object.freeze({ fullLen: 1.15, early: 0.34, late: 0.67 });
export function powerShape(power, out = { strength: 1, length: 1 }) {
  const p = clamp01(power);
  const k = PLAY.powerFloor + (1 - PLAY.powerFloor) * p;
  out.strength = k;
  out.length = POWER.fullLen * k;
  return out;
}

/**
 * A flash bubble's cards leave from where it is: the nearer it is, the shorter their flight. Round 8 (the owner: "the
 * bubbles always drop the images to close to us, and we got not much time to pop them"): wherever the bubble is when
 * it pops, its cards fly at least FLASH.leastS before they reach the edge, and a far one's much more: the plan's
 * flight (flyS, at least PLAY.flightS) plus FLASH.farExtraS for a bubble at the start of its way, falling evenly to
 * FLASH.leastS for one at the edge. near is the share of its way's DISTANCE the bubble had come (0 far, 1 at the edge).
 * The arrival lands on the beat nearest that which is at least FLASH.leastS away. Answers the arrival time.
 */
export const FLASH = Object.freeze({ leastS: 1.2, farExtraS: 0.4, outM: 2.1 });
/** The flight (s) a flash bubble's cards want when it pops at the share `near` of its way's distance. */
export function flashFlight(flyS, near) {
  const full = Math.max(PLAY.flightS, Number(flyS) || PLAY.flightS) + FLASH.farExtraS;
  return FLASH.leastS + (full - FLASH.leastS) * (1 - clamp01(near));
}
/**
 * How far out (metres) a flash bubble's cards are thrown before they come in, for a bubble at the share `near` of its
 * way: none from far out, FLASH.outM from the edge, so a card thrown from near the player goes out toward the video
 * and back over its flight (rules.js cardPath, its `out`), instead of creeping the last few centimetres.
 */
export function flashOut(near) { const n = clamp01(near); return FLASH.outM * n * n * (3 - 2 * n); }
export function flashArrive(grid, t, flyS, near) {
  const fly = flashFlight(flyS, near);
  const want = t + fly;
  if (!grid) return want;
  const c = beatCount(grid, want);
  const prev = c > 0 ? beatTime(grid, c - 1) : null, next = beatTime(grid, c);
  const lo = t + FLASH.leastS - 1e-6;
  const okPrev = prev != null && prev >= lo, okNext = next != null && next >= lo;
  if (okPrev && okNext) return want - prev <= next - want ? prev : next;
  if (okPrev) return prev;
  if (okNext) return next;
  return want;
}

/** The bubble kinds of round 4, each showing what it holds; a flash throws PLAY.flashCards cards when it is shot. */
export const BUBBLE_KINDS = Object.freeze(['subliminal', 'spiral', 'glitch', 'flash']);

/**
 * One plan entry made safe: inside the play window, popAt a number, at = popAt - PLAY.leadS unless the plan said
 * earlier, a type ('bubble' unless 'card'), a bubble's kind (one of BUBBLE_KINDS, else 'flash' when the entry carries
 * cards, else 'subliminal'), for a flash its cards (PLAY.flashCards, az and el inside the strike zone; the plan's
 * cutAt is kept only as how long each flies after the shot, at least PLAY.flightS), and for a lone card its arrival at
 * the edge when the plan gives one (edge { cutAt, az, el }, else null).
 */
export function cleanEntry(e) {
  if (!e || !Number.isFinite(Number(e.popAt))) return null;
  const popAt = Number(e.popAt);
  const at = Number.isFinite(Number(e.at)) ? Math.min(Number(e.at), popAt) : popAt - PLAY.leadS;
  // round 5: a hand-made level says where a target appears (aim, degrees about straight ahead), held in the window;
  // round 6: a plan's own place may be anywhere on the video's face (sync/plan.js FACE_LIMIT, the seated window and more)
  const aim = e.aim && Number.isFinite(Number(e.aim.az)) && Number.isFinite(Number(e.aim.el)) ? e.aim : null;
  const azMax = aim ? PLAY.spawnAzDeg : Math.max(PLAY.spawnAzDeg, FACE_LIMIT.azDeg);
  const elLo = aim ? PLAY.spawnElDeg[0] : Math.min(PLAY.spawnElDeg[0], FACE_LIMIT.elDeg[0]);
  const elHi = aim ? PLAY.spawnElDeg[1] : Math.max(PLAY.spawnElDeg[1], FACE_LIMIT.elDeg[1]);
  const az = clamp(Number(aim ? aim.az : e.az) || 0, -azMax, azMax);
  const el = clamp(Number(aim ? aim.el : e.el) || 0, elLo, elHi);
  const type = e.type === 'card' ? 'card' : 'bubble';
  const list = Array.isArray(e.cards) ? e.cards : [];
  let kind = null;
  if (type === 'bubble') kind = BUBBLE_KINDS.includes(e.kind) ? e.kind : list.length ? 'flash' : 'subliminal';
  const cards = [];
  if (kind === 'flash') {
    for (let i = 0; i < PLAY.flashCards; i++) {
      const c = list[i] || null;
      const off = PLAY.flashCards === 1 ? 0 : (i / (PLAY.flashCards - 1)) * 2 - 1;
      const flyS = c && Number.isFinite(Number(c.cutAt)) ? Math.max(PLAY.flightS, Number(c.cutAt) - popAt) : PLAY.flightS + 0.3 * i;
      cards.push({ flyS, az: clamp(c ? Number(c.az) || 0 : az * 0.4 + off * 15, -PLAY.strikeAzDeg, PLAY.strikeAzDeg),
        el: clamp(c ? Number(c.el) || 0 : -4 + 3 * (1 - off * off), PLAY.strikeElDeg[0], PLAY.strikeElDeg[1]), i });
    }
  }
  // a lone card's own arrival at the edge, when the plan gives it (else the lane works it out: edgeOf, travelEnd)
  let edge = null;
  if (type === 'card' && list[0] && Number.isFinite(Number(list[0].cutAt)) && Number(list[0].cutAt) > popAt) {
    edge = { cutAt: Math.max(Number(list[0].cutAt), popAt + 1), az: clamp(Number(list[0].az) || 0, -PLAY.strikeAzDeg, PLAY.strikeAzDeg),
      el: clamp(Number(list[0].el) || 0, PLAY.strikeElDeg[0], PLAY.strikeElDeg[1]) };
  }
  // pass 30 (lane CHOREO, round 3): the figure a target belongs to (a whole number 1 to 255, shared by one figure's
  // targets; sync/choreo.js), else none: a target without one flies as before
  const fig = Number.isInteger(e.fig) && e.fig >= 1 && e.fig <= 255 ? e.fig : 0;
  return fig ? { type, kind, at, popAt, az, el, cards, edge, aimed: !!aim, fig } : { type, kind, at, popAt, az, el, cards, edge, aimed: !!aim };
}

/**
 * Pass 30 (lane CHOREO, round 3): ONE bow for every card of one figure, so the figure flies in as a formation instead
 * of each card bowing its own way (the owner: the levels read as random). The sign and size come from the figure's
 * number and the level's salt (figureSalt), never from a random call: the same level always flies the same. Metres,
 * signed, the size within today's 0.4 to 0.8 of FLIGHT.bowM.
 */
export function figureBow(fig, salt) {
  let h = Math.imul((fig | 0) ^ 0x5bd1e995, 0x27d4eb2d) ^ (salt | 0);
  h = Math.imul(h ^ (h >>> 15), 0x85ebca6b); h ^= h >>> 13;
  return ((h & 1) ? 1 : -1) * FLIGHT.bowM * (0.4 + 0.4 * (((h >>> 8) & 0xffff) / 0xffff));
}
/** A level's salt for figureBow: a small hash of its id (a string or a number). */
export function figureSalt(id) {
  const s = id == null ? '' : typeof id === 'string' ? id : String(id);
  let h = 0x811c9dc5;
  for (let i = 0; i < s.length; i++) h = Math.imul(h ^ s.charCodeAt(i), 0x01000193);
  return h | 0;
}

// ---------------------------------------------------------------- the lane's own plan (no level)
/** A small seeded random from an integer (the same beat always deals the same target). */
export function seeded(n) {
  let s = (Math.imul((n | 0) + 0x9e3779b9, 0x85ebca6b) ^ 0xc2b2ae35) >>> 0;
  return () => { s = (s + 0x6d2b79f5) >>> 0; let t = s; t = Math.imul(t ^ (t >>> 15), t | 1); t ^= t + Math.imul(t ^ (t >>> 7), t | 61); return ((t ^ (t >>> 14)) >>> 0) / 4294967296; };
}

/**
 * The target the lane deals on beat B of a grid when no plan came from the sync lane: one every 4 beats, ripening on
 * beat B (it appears PLAY.leadS before), a lone card and a bubble by turns, the bubbles' kinds in rotation so each
 * comes round. Answers the entry with `next` (the beat of the one after), or null past the grid. Round 6: its place is
 * the n-th of the even spread over the video's face (face: degrees, sync/heart.js faceDeg; the portrait default).
 */
export const OWN_SPREAD_SEED = 0x0c07;
export function ownTarget(grid, B, face = FACE_DEFAULT) {
  const popAt = beatTime(grid, B);
  if (popAt == null) return null;
  const n = Math.floor(B / 4);
  const { az, el } = spreadPlace(n, OWN_SPREAD_SEED, face);
  const type = n % 2 === 0 ? 'card' : 'bubble';
  const kind = type === 'bubble' ? BUBBLE_KINDS[Math.floor(n / 2) % BUBBLE_KINDS.length] : null;
  return { type, kind, at: popAt - PLAY.leadS, popAt, az, el, cards: [], beat: B, next: B + 4 };
}
/** The first beat on which the lane's own plan deals, at or after t plus the lead. */
export function firstOwnBeat(grid, t) {
  return Math.max(2, beatCount(grid, t + PLAY.leadS + 0.05));
}

// ---------------------------------------------------------------- a card's flight (far to near)
/**
 * FLIGHT: how a card flies from far out to the edge at arm's length (round 3, kept): it leaves at PLAY.cardGrow[0] of
 * its full size and reaches the edge at full size, eased out so it slows into the edge; the path bows a little to one
 * side and arches a little up, and the card unwinds a slow roll. birthS: a thrown card (a flash bubble's) bursts out
 * smaller with a small overshoot. A lone card floats: CARD_TRAVEL is how long it takes from its kick to the edge.
 */
export const FLIGHT = Object.freeze({ bowM: 0.32, liftM: 0.2, spinRad: Math.PI * 0.55, birthS: 0.22, ease: 2 });
export const CARD_TRAVEL = Object.freeze({ beats: 11, leastS: 4.3 });   // pass 25 (LEVELS): about 30 % slower (was 6 beats, 2.4 s); pass 27 (FLIGHT): about 40 % longer (was 8 beats, 3.1 s)

/**
 * Pass 32 (PLAY; the owner: "lets also make the cards overall bigger by 10 % (the targets)"): every flying card
 * target (plain, barred, wild, and a card a flash bubble threw) is drawn this much larger, and its hit area, its bars,
 * its glow and its cut halves with it (all read the card's scale). The small cards inside a flash bubble, the
 * bubbles and every texture are unchanged.
 */
export const CARD_GROW = 1.1;
/**
 * Pass 32 (PLAY): two cards can wait on one spot at the edge; each card is pushed (layer % steps) * stepM metres along
 * its own ray from the player, away from the eye, so two cards on one spot sit on two surfaces. The aim point and the
 * hit area move by no more than that. Join of pass 32: one step of 1 mm for every picture layer (the pool holds 22),
 * not four steps of 2 mm, so no two live cards share a push; the largest push is 31 mm, which shrinks a near card by under 5 %.
 */
export const NUDGE = Object.freeze({ stepM: 0.001, steps: 32 });
/** The push (metres) for a card on picture layer `layer`. */
export function nudgeM(layer) { const l = Math.abs(Math.floor(Number(layer) || 0)); return (l % NUDGE.steps) * NUDGE.stepM; }

/** When a lone card ripening on popAt reaches the edge: on the beat CARD_TRAVEL.beats after its kick, or the first after that leastS on. */
export function travelEnd(grid, popAt) {
  const step = 60 / ((grid && grid.bpm) || 100);
  const n = beatCount(grid, popAt + 1e-3) - 1;
  for (let m = n + CARD_TRAVEL.beats; m < n + CARD_TRAVEL.beats + 64; m++) {
    const b = beatTime(grid, m);
    if (b == null) break;
    if (b >= popAt + CARD_TRAVEL.leastS - 1e-6) return b;
  }
  return Math.max(popAt + CARD_TRAVEL.beats * step, popAt + CARD_TRAVEL.leastS);
}

/** A card's size as a share of its full size at the edge, for its flight share e (0 far out, 1 at the edge). */
export function growAt(e) { return PLAY.cardGrow[0] + (PLAY.cardGrow[1] - PLAY.cardGrow[0]) * clamp01(e); }

/**
 * Where a card is at time t on its way from `from` (at t0) to the edge `to` (at t1), and past t1 where it waits and
 * dissolves (it drifts EDGE.driftM toward the eye). Writes out { x, y, z, u, e, spin, scale, edge } and answers it.
 * birth true: a thrown card's overshoot at its start (a lone card has ripened in place instead).
 */
export function cardPath(out, from, to, t0, t1, t, bow = FLIGHT.bowM, birth = true, away = 0) {
  const span = Math.max(0.05, t1 - t0);
  const u = clamp01((t - t0) / span);
  const e = 1 - Math.pow(1 - u, FLIGHT.ease);
  const arch = Math.sin(Math.PI * e);
  let sx = -(to.z - from.z), sz = to.x - from.x;
  let sl = Math.hypot(sx, sz);
  // round 8: a card thrown from near the player has almost no way to go; its sideways bow then takes the eye's own
  // right (square to the line of sight) so the bow and the throw out still have a direction
  if (sl < 1e-4) { sx = -(from.z + to.z); sz = from.x + to.x; sl = Math.hypot(sx, sz); }
  sl = sl || 1; sx /= sl; sz /= sl;
  out.x = from.x + (to.x - from.x) * e + sx * bow * arch;
  out.y = from.y + (to.y - from.y) * e + FLIGHT.liftM * arch;
  out.z = from.z + (to.z - from.z) * e + sz * bow * arch;
  // round 8 (lane FAR): `away` metres out and back along the line of sight through the middle of its way, at the
  // most half way along it (4 e (1 - e)): a near flash bubble's cards go out toward the video, then come in
  if (away > 0) {
    const mx = (from.x + to.x) / 2, my = (from.y + to.y) / 2, mz = (from.z + to.z) / 2;
    const ml = Math.hypot(mx, my, mz) || 1;
    const k = away * 4 * e * (1 - e);
    out.x += (mx / ml) * k; out.y += (my / ml) * k; out.z += (mz / ml) * k;
  }
  out.edge = t >= t1;
  if (out.edge) {
    const k = clamp01((t - t1) / Math.max(0.05, EDGE.waitS + EDGE.goS)) * EDGE.driftM;
    const L = Math.hypot(to.x, to.y, to.z) || 1;
    out.x -= (to.x / L) * k; out.y -= (to.y / L) * k; out.z -= (to.z / L) * k;
  }
  out.u = u; out.e = e;
  out.spin = (1 - e) * FLIGHT.spinRad * (bow < 0 ? -1 : 1);
  const b = birth ? clamp01((t - t0) / FLIGHT.birthS) : 1;
  out.scale = growAt(e) * (b >= 1 ? 1 : 0.45 + 0.55 * b + 0.16 * Math.sin(Math.PI * b));
  return out;
}

/**
 * EDGE: a card nobody shot reaches the edge, waits a moment (waitS, breathing) and dissolves softly over goS (the
 * deck's pop, its glow rising over at least 0.3 s, never white). No payload any more (round 4: the bubbles carry the
 * effects) and no sound. It can be shot until the frame it is gone.
 */
export const EDGE = Object.freeze({ waitS: 0.35, goS: 0.6, driftM: 0.025, breathe: 0.02 });
/** The edge's look at age a seconds after arrival: { scale, fade, glow, pop (0..1 through the dissolve), done }. */
export function edgeLook(a, out = { scale: 1, fade: 1, glow: 0, pop: 0, done: false }) {
  if (a < EDGE.waitS) {
    const w = clamp01(a / EDGE.waitS);
    out.scale = 1 + EDGE.breathe * Math.sin(Math.PI * 2 * w) * w;
    out.fade = 1; out.glow = 0.35 + 0.3 * w; out.pop = 0; out.done = false;
    return out;
  }
  const u = clamp01((a - EDGE.waitS) / EDGE.goS);
  out.scale = 1 + 0.12 * smooth(u);
  out.fade = 1 - smooth(u);
  out.glow = 0.65 - 0.3 * u;
  out.pop = u; out.done = u >= 1;
  return out;
}
/** The whole time a card is in the air after it reaches the edge. */
export const EDGE_S = EDGE.waitS + EDGE.goS;

// ---------------------------------------------------------------- the shot
/**
 * AIM: the cone a shot takes, in degrees from the target's edge as seen from the hand: PLAY.aimConeDeg near, growing
 * by farExtraDeg between farFromM and farToM (a hand is never steady, and a far card is only a few degrees wide).
 * minR: the least radius a target counts for in the aim (a target swelling in from nothing in its first frame is
 * still a target, shot as if it were already this big). boltS: how long the bolt of light takes to reach its point.
 */
export const AIM = Object.freeze({ coneDeg: PLAY.aimConeDeg, farExtraDeg: 1.8, farFromM: 1.0, farToM: 4.5, minR: 0.06, maxM: 12, boltMps: FEEL.headMps });   // pass 16: the shot's own speed (was 45)
/** The cone (degrees) for a target `dist` metres from the hand. */
export function aimCone(dist) {
  const k = smooth((Math.max(0, dist) - AIM.farFromM) / (AIM.farToM - AIM.farFromM));
  return AIM.coneDeg + AIM.farExtraDeg * k;
}
/** The radius a target counts for in the aim: its drawn radius, never less than AIM.minR. */
export function aimR(r) { return Math.max(AIM.minR, Number(r) || 0); }

/**
 * A shot along the unit ray o + s d against a ball (centre c, radius R). Answers null, or { s, gap, point }: s the
 * distance along the ray where it enters (or where it passes nearest, for a near miss), gap 0 for a real entry, else
 * the degrees between the ray and the ball's edge (a hit while gap <= aimCone of the distance), point where the shot
 * lands on the target (the entry point, or the ball's point nearest the ray). Pure; out is optional scratch.
 */
export function aimBall(o, d, c, R, out = null, wide = 1) {   // pass 20 (BUFF): wide scales the cone (the multiplier's step, a pierce)
  const ox = o.x - c.x, oy = o.y - c.y, oz = o.z - c.z;
  const b = ox * d.x + oy * d.y + oz * d.z;
  const cc = ox * ox + oy * oy + oz * oz - R * R;
  const disc = b * b - cc;
  const res = out || { s: 0, gap: 0, point: { x: 0, y: 0, z: 0 } };
  if (disc >= 0) {
    const sq = Math.sqrt(disc);
    let s = -b - sq;
    if (s < 0) { if (-b + sq < 0) return null; s = 0; }
    res.s = s; res.gap = 0;
    res.point.x = o.x + d.x * s; res.point.y = o.y + d.y * s; res.point.z = o.z + d.z * s;
    return res;
  }
  const along = -b;
  if (!(along > 0)) return null;
  const L = Math.sqrt(ox * ox + oy * oy + oz * oz);
  const cx = oy * d.z - oz * d.y, cy = oz * d.x - ox * d.z, cz = ox * d.y - oy * d.x;
  const gap = (Math.atan2(Math.sqrt(cx * cx + cy * cy + cz * cz), along) - Math.asin(Math.min(1, R / L))) / DEG;
  if (gap > aimCone(L) * wide) return null;
  // the ball's point nearest the ray: from the centre toward the ray's nearest point, R out
  const px = o.x + d.x * along - c.x, py = o.y + d.y * along - c.y, pz = o.z + d.z * along - c.z;
  const pl = Math.hypot(px, py, pz) || 1;
  res.s = Math.max(0, along - R); res.gap = gap;
  res.point.x = c.x + px / pl * R; res.point.y = c.y + py / pl * R; res.point.z = c.z + pz / pl * R;
  return res;
}

/**
 * A shot against a flat target (a card or a word): centre c, unit right r and up u, half sizes hw, hh. The ray meets
 * its plane inside the box grown by the cone at that distance (a real hit when inside the box itself); seen edge on,
 * or behind the ray, the box counts as a ball of its half diagonal. Answers null or { s, gap, point } as aimBall.
 */
export function aimBox(o, d, c, r, u, hw, hh, out = null, wide = 1) {
  const res = out || { s: 0, gap: 0, point: { x: 0, y: 0, z: 0 } };
  const nx = r.y * u.z - r.z * u.y, ny = r.z * u.x - r.x * u.z, nz = r.x * u.y - r.y * u.x;
  const dn = d.x * nx + d.y * ny + d.z * nz;
  const diag = Math.max(AIM.minR, Math.hypot(hw, hh));
  if (Math.abs(dn) < 0.2) return aimBall(o, d, c, diag, res, wide);
  const s = ((c.x - o.x) * nx + (c.y - o.y) * ny + (c.z - o.z) * nz) / dn;
  if (!(s > 0)) return aimBall(o, d, c, diag, res, wide);
  const px = o.x + d.x * s - c.x, py = o.y + d.y * s - c.y, pz = o.z + d.z * s - c.z;
  const lx = px * r.x + py * r.y + pz * r.z, ly = px * u.x + py * u.y + pz * u.z;
  const ex = Math.max(0, Math.abs(lx) - Math.max(hw, AIM.minR * 0.6)), ey = Math.max(0, Math.abs(ly) - Math.max(hh, AIM.minR * 0.6));
  const miss = Math.hypot(ex, ey);
  const gap = miss > 0 ? Math.atan2(miss, s) / DEG : 0;
  if (gap > aimCone(s) * wide) return null;
  // the point on the target: the ray's meeting point, held inside the box
  const qx = clamp(lx, -hw, hw), qy = clamp(ly, -hh, hh);
  res.s = s; res.gap = gap;
  res.point.x = c.x + r.x * qx + u.x * qy; res.point.y = c.y + r.y * qx + u.y * qy; res.point.z = c.z + r.z * qx + u.z * qy;
  return res;
}

/**
 * Which of two aim answers wins: a real entry beats every near miss and the nearer real entry wins (the first thing
 * the bolt meets); among near misses the one nearer the aim wins, and the nearer one on a tie. Pure.
 */
export function betterAim(a, b) {
  if (!b) return true;
  if (!a) return false;
  if ((a.gap === 0) !== (b.gap === 0)) return a.gap === 0;
  if (a.gap === 0) return a.s < b.s;
  if (Math.abs(a.gap - b.gap) > 1e-6) return a.gap < b.gap;
  return a.s < b.s;
}

// ---------------------------------------------------------------- PERFECT
/**
 * The small text at the hit point: on the beat, PERFECT with its points beside it in gold; off the beat only the
 * points. It rises a little (riseK of its height) and is gone by lifeS: in over inS, held, faded out from holdS.
 * h: its height at arm's length (metres); it grows with the distance so it reads the same size to the eye.
 */
export const FLOAT = Object.freeze({ lifeS: 0.55, inS: 0.05, holdS: 0.24, riseK: 1.4, h: 0.032, maxK: 7 });
/** The text's look at age a: { alpha, rise (0..1 of its rise), done }. */
export function floatLook(a, out = { alpha: 0, rise: 0, done: false }) {
  out.done = !(a < FLOAT.lifeS);
  if (out.done) { out.alpha = 0; out.rise = 1; return out; }
  out.alpha = a < FLOAT.inS ? a / FLOAT.inS : a < FLOAT.holdS ? 1 : 1 - smooth((a - FLOAT.holdS) / (FLOAT.lifeS - FLOAT.holdS));
  out.rise = 1 - Math.pow(1 - clamp01(a / FLOAT.lifeS), 2);
  return out;
}
/** How much bigger than at arm's length a point `dist` metres from the eye answers (1 near, up to FLOAT.maxK). */
export function farK(dist, near = 0.65) { return Math.max(1, Math.min(FLOAT.maxK, (Number(dist) || 0) / near)); }

// ---------------------------------------------------------------- the ghost (?auto=1)
/**
 * When the ghost shoots target number n (counted as they appear) that appears at `at`, ripens on popAt and is gone at
 * end. Null for about one in five (left unshot: a bubble then pops itself at the edge). Mostly on its kick (on the
 * beat, early on its way); one in ten in the very frame it appears; some off the beat (half a beat after a beat);
 * some on a later beat while it travels, one in ten late on its way (six beats on) and one in ten in its last
 * moment. Answers { at: time, why } so a probe can tell them apart.
 */
export const GHOST = Object.freeze({ every: 10 });
export function ghostShot(n, at, popAt, end, grid = null) {
  const k = ((n | 0) % GHOST.every + GHOST.every) % GHOST.every;
  const step = 60 / ((grid && grid.bpm) || 100);
  if (k === 4 || k === 9) return null;
  if (k === 1) return { at, why: 'first' };
  if (k === 3) return { at: Math.min(end - 0.05, popAt + step * 1.5), why: 'off' };
  if (k === 6 || k === 7) {
    // 'later' on a beat a little after its kick; round 5: 'late' on a beat well along its way, when it is near and
    // costs more (a bubble at about three quarters of its approach)
    const want = popAt + step * (k === 6 ? 3 : 6);
    let t = want;
    if (grid) { const c = beatCount(grid, want); const b = beatTime(grid, c); if (b != null) t = b; }
    return t < end - 0.02 ? { at: t, why: k === 6 ? 'later' : 'late' } : { at: popAt, why: 'beat' };
  }
  if (k === 8) return { at: end - 0.03, why: 'last' };
  return { at: popAt, why: 'beat' };
}

// ---------------------------------------------------------------- juice
/** Musical playback-rate steps the combo climbs, one step every COMBO_PER_STEP hits. */
export const PITCH_STEPS = Object.freeze([1, 1.122, 1.26, 1.498, 1.682, 2]);
export const COMBO_PER_STEP = 4;
export function pitchFor(combo) { return PITCH_STEPS[Math.min(PITCH_STEPS.length - 1, Math.floor(Math.max(0, combo) / COMBO_PER_STEP))]; }

/** When a hit's sound starts, in seconds from now: an on-beat hit that came early is held to its beat. */
export function soundDelay(err, onBeat) { return onBeat && err < 0 ? Math.min(ONBEAT_S, -err) : 0; }

/** The haptic ticks: the shot's own short kick, and a hit's by weight, scaled by the option `buzz`. */
export const HAPTICS = Object.freeze({ shot: { intensity: FEEL.buzzShot, ms: FEEL.buzzShotMs }, pop: { intensity: FEEL.buzzPop, ms: FEEL.buzzPopMs },
  cut: { intensity: FEEL.buzzCut, ms: FEEL.buzzCutMs }, echo: { intensity: FEEL.buzzEcho, ms: FEEL.buzzEchoMs, afterMs: FEEL.buzzEchoAfterMs },
  streak: FEEL.buzzStreak });
export const BUZZ = Object.freeze({ soft: 0.7, firm: 1, off: 0 });
export function hapticsFor(kind, onBeat, buzz = 'firm', streak = 0) {
  const k = BUZZ[buzz] != null ? BUZZ[buzz] : 1;
  if (!(k > 0)) return [];
  if (kind === 'shot') return [{ intensity: clamp01(HAPTICS.shot.intensity * k), ms: HAPTICS.shot.ms, afterMs: 0 }];
  if (kind !== 'pop' && kind !== 'cut' && kind !== 'word') return [];
  const main = kind === 'pop' ? HAPTICS.pop : HAPTICS.cut;
  // pass 15: a streak firms the hit's tick (streak 0..1, full at FEEL.streakFull hits in a row)
  const out = [{ intensity: clamp01((main.intensity + HAPTICS.streak * clamp01(streak)) * k), ms: main.ms, afterMs: 0 }];
  if (onBeat) out.push({ intensity: clamp01(HAPTICS.echo.intensity * k), ms: HAPTICS.echo.ms, afterMs: HAPTICS.echo.afterMs });
  return out;
}

/**
 * The small shake on a hit: in the headset the play field and the room shell jolt a few millimetres along the shot
 * and settle inside SHAKE.lifeS; on the flat page the camera turns a few pixels. Option `shake`: soft, strong or off;
 * nothing at all when the dome's motion is low. The camera and the rig are never moved in the headset.
 */
export const SHAKE = Object.freeze({ lifeS: FEEL.joltS, popM: FEEL.joltPopM, cutM: FEEL.joltCardM, beatMul: FEEL.joltBeat, maxM: FEEL.joltMaxM,
  flatRadPerM: FEEL.flatRadPerM, screenK: FEEL.screenK, roomK: FEEL.roomK });
export const SHAKE_SIZE = Object.freeze({ soft: 1, strong: 1.8, off: 0 });
export function shakeAmp(kind, onBeat, choice = 'soft', low = false) {
  if (low) return 0;
  const k = SHAKE_SIZE[choice] != null ? SHAKE_SIZE[choice] : 1;
  const a = (kind === 'pop' ? SHAKE.popM : SHAKE.cutM) * (onBeat ? SHAKE.beatMul : 1) * k;
  return Math.min(SHAKE.maxM * Math.max(1, k), a);
}
/**
 * Pass 29 (the owner: "lets add some screenshake for when the cards or bubble hit us"): the jolt when a target reaches
 * the player unshot. About three times a shot's jolt and twice as long, so it reads as being hit; the video screen moves
 * SHAKE.screenK times as much again (a card: about 0.7 degrees at 5 m). As every jolt it moves the field, the room and
 * the video, never the camera or the rig; none at low motion or with the shake option off.
 */
export const STRUCK = Object.freeze({ cardM: 0.010, bubbleM: 0.007, lifeS: 0.32, maxM: 0.02, downK: 0.45 });
export function struckAmp(by, choice = 'soft', low = false) {
  if (low) return 0;
  const k = SHAKE_SIZE[choice] != null ? SHAKE_SIZE[choice] : 1;
  return Math.min(STRUCK.maxM, (by === 'card' ? STRUCK.cardM : STRUCK.bubbleM) * k);
}
/** The jolt's shape over its life: out and back once with a small rebound, zero at 0 and at the end. */
export function shakeAt(age, life = SHAKE.lifeS) {
  if (!(age > 0) || !(life > 0) || age >= life) return 0;
  const u = age / life;
  return Math.sin(u * Math.PI * 2.5) * (1 - u) * (1 - u);
}

/** How many sparks a hit throws: more on the beat and as the combo grows; option `sparks`. */
export const SPARKS = Object.freeze({ few: 0.5, some: 1, lots: 1.6 });
export function sparkCount(kind, onBeat, combo, choice = 'some') {
  const k = SPARKS[choice] != null ? SPARKS[choice] : 1;
  const base = kind === 'pop' ? FEEL.sparksPop : FEEL.sparksCard + FEEL.sparksPerStreak * Math.min(FEEL.streakFull, Math.max(0, Number(combo) || 0));
  return Math.max(2, Math.round(base * (onBeat ? FEEL.sparksBeat : 1) * k));
}
