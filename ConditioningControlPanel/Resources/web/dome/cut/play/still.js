/* ============================================================================
 * dome/cut/play/still.js - pass 20, lane STILL: the play lane's own rules for
 * the Stillness and the multiplier (contract ROUND 12). Pure: no three.js, no
 * DOM, so node tests drive it bare. The rules of the hold itself (the charge,
 * the marks, the release times, the field clock) are the contract's
 * (core/flow.js); this file only answers what the play lane must decide:
 *
 *   - the score: every hit's points times cut.mult.x (and a released mark's
 *     times its own `mul`), booked as rules.js bookHit books them;
 *   - (pass 24) how a marked shot streaks into its target at the release, the
 *     fx clock a break plays on, and how loud a release pop sounds;
 *   - which marked effect bubble plays its payload (only the last one);
 *   - the charge ring at the hand: how many of its dots are lit, eased so it
 *     never jumps.
 *
 * Every number here is a guess for the owner's hands, eyes and ears.
 * ==========================================================================*/

import { PLAY } from '../core/contract.js';
import { bookHit, PITCH_STEPS } from './rules.js';
import { FEEL } from './shotFx.js';

export const MARK = Object.freeze({
  streakM: 0.7,         // pass 24: in the release a shot's light line shrinks to a streak this long behind its head
  sealFrom: 1.75,       // the seal starts this many target radii out...
  sealTo: 1.12,         // ...and tightens to this many
  sealS: 0.35,          // over this long (real time: the player's own answer, never slowed)
  sealW: 0.0022,        // its line, metres per metre from the eye (at least one metre)
  pipGap: 0.26,         // the pips (one per place in the order) sit this many radians apart at the seal's top
  pipR: 0.0042,         // a pip's radius, metres per metre from the eye (at least 0.65 m)
  fadeS: 0.35,          // a seal and its comet go over this long (a pop, a cancel), never in one frame
  headGlow: 1.6,        // the hanging comet's soft glow, this many ball radii across...
  headA: 0.32,          // ...this bright
  lineW: 0.0009,        // the frozen light line's half width at the hand, metres...
  linePerM: 0.0007,     // ...plus this per metre from the eye
  lineA: 0.55,          // and its brightness
  popShare: 0.55,       // a released mark's points text is this size of a hit's (few numbers, nothing larger)
});

export const CHARGE = Object.freeze({
  r: 0.019,             // the ring at the hand, metres (the flat page's by the pointer: rFlat at flatM out)
  rFlat: 0.011,
  flatM: 0.6,
  flatOff: 0.02,        // the flat page's ring sits this far right of and below the pointer, metres at flatM
  dots: 24,             // the lit dots round it
  dotR: 0.0016,         // a dot's radius, metres (the flat ring's scaled with it)
  trackA: 0.16,         // the faint ring under the dots, always shown in play
  readyA: 0.12,         // the steady glow behind a full ring
  easeS: 0.3,           // the shown charge moves at most a whole ring in this long, so it never jumps
  forward: 0.025,       // the ring sits this far along the controller's aim, metres
});

const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : (v === v ? v : 0));

/** The multiplier in force: cut.mult.x in play with the rules on, else 1 (a theater mode, a take, flow=off). */
export function multOf(cut) {
  if (!cut || !cut.flowOn || cut.theater || cut.recording) return 1;
  const x = cut.mult && Number(cut.mult.x);
  return x > 0 ? x : 1;
}

/**
 * Book a hit as rules.js bookHit does (the combo, the counts, the points), times k: the points booked and answered are
 * round(points * k). At k 1 it is bookHit exactly.
 */
export function bookMul(score, kind, onBeat, k = 1) {
  const p = bookHit(score, kind, onBeat);
  const m = Number(k) > 0 ? Number(k) : 1;
  if (m === 1 || !p) return p;
  const q = Math.round(p * m);
  score.score += q - p;
  return q;
}

/**
 * Pass 24: a marked shot's share of its way at real time now. In the hold: core/flow.js flightShare (slowed, never
 * arriving). After the hold's end `until`: from that share s0 to 1 at its pop popT, accelerating (the streak; motion
 * low: an even pace, no stretch). 1 from popT on.
 */
export function streakShare(now, s0, until, popT, low = false) {
  if (!(now > until)) return s0;
  if (!Number.isFinite(popT) || popT <= until) return now >= popT ? 1 : s0;
  const u = clamp01((now - until) / (popT - until));
  const e = low ? u : u * u;
  return s0 + (1 - s0) * e;
}

/**
 * Pass 24: the clock of what is already breaking (a popping bubble, a card being cut, its droplets and sparks): the
 * field's slow rate while the hold runs, normal speed the moment it ends (never the catch-up's hurry).
 */
export function fxRate(still) {
  if (!still || !still.on) return 1;
  const r = Number(still.rate);
  return Number.isFinite(r) && r > 0 ? Math.min(1, r) : 1;
}

/** Pass 24: the share of a released shot's way its streak line starts at (full motion: MARK.streakM behind the head). */
export function streakBase(share, len, low = false) {
  if (low || !(len > 1e-6)) return 0;
  return Math.max(0, share - MARK.streakM / len);
}

/**
 * The age (s) a shot record (shotFx.js) must have for its head to be s metres along its way of len metres in a flight
 * of `flight` seconds (the inverse of shotFx along): how the play lane holds a comet short and walks it home.
 */
export function ageAt(s, len, flight) {
  if (!(len > 1e-6) || !(flight > 0)) return 0;
  const u = clamp01(s / len);
  return flight * Math.pow(u, 1 / FEEL.launchEase);
}

/** The pop's pitch for the i-th mark of a release (0-based): the combo's ladder, restarted per release. */
export function releaseRate(i) { return PITCH_STEPS[Math.max(0, Math.min(PITCH_STEPS.length - 1, i | 0))]; }

/**
 * Which mark of a release plays its payload: the LAST of the marked effect bubbles (a flash bubble throws its cards as
 * always and is no payload). marks: the release's [{ type, id }]; kindOf(id) a bubble's kind or null. Answers its id.
 */
export function payloadMark(marks, kindOf) {
  if (!Array.isArray(marks)) return null;
  for (let i = marks.length - 1; i >= 0; i--) {
    const m = marks[i];
    if (!m || m.type !== 'bubble') continue;
    const k = kindOf ? kindOf(String(m.id)) : null;
    if (k && k !== 'flash') return String(m.id);
  }
  return null;
}

/**
 * Pass 27 (LASER): the cards a flash bubble throws while a hold runs. At the field's own slow rate they would sit in a
 * clump on the bubble's spot for the whole hold (the hold moves the field about 0.05 s), so the beam that opened the
 * bubble could only cut all three at once. Instead their way runs ahead of the field by `lead` seconds: while the hold
 * runs the lead grows at `rate` less the field's rate (they come out slowly, fanned, about 0.3 of real speed), up to
 * `leadS`; from the hold's end it shrinks by `settle` of every field second, so the card's own clock never stops or runs
 * back and it still reaches the edge on its beat. Low motion keeps it (the cards still have to come out).
 */
export const SPILL = Object.freeze({ rate: 0.3, leadS: 0.4, settle: 0.4 });

/**
 * A thrown card's lead (s) after a frame in which the song moved dt seconds and the field dft (both on the game's own
 * clocks, cut.time and cut.fieldTime, so a slow frame or a probe's clock changes nothing); spilling: it was thrown in
 * this hold and the hold still runs. Its way's clock (field time plus lead) then runs at SPILL.rate of the song, never
 * slower than the field.
 */
export function spillLead(lead, dt, dft, spilling) {
  const l = Number(lead) > 0 ? Number(lead) : 0;
  const s = Number(dt) > 0 ? Number(dt) : 0;
  const f = Number(dft) > 0 ? Number(dft) : 0;
  if (spilling) return Math.min(SPILL.leadS, Math.max(l, l + SPILL.rate * s - f));
  return Math.max(0, l - f * SPILL.settle);
}

/**
 * Pass 27 (LASER): a card a flash bubble throws lets the beam through until the beam has left it once, so the beam
 * that opened the bubble does not cut its cards in the same breath. off: the card still waits for the beam to leave;
 * touching: the beam touches it this frame. Answers { cut, off } (whether to cut now, the flag for the next frame).
 */
export function beamGate(off, touching, out = { cut: false, off: false }) {
  out.cut = !off && !!touching;
  out.off = !!off && !!touching;
  return out;
}

/** A bubble that goes off at its edge: its power. The catch-up (and the hold) carry it there softly (PLAY.powerFloor). */
export function edgePower(still, soft, softPower) {
  if (soft) return softPower;
  return still && (still.on || still.catching) ? PLAY.powerFloor : 1;
}

/** The seal's radius `age` seconds after its mark, for a target of radius R (low motion: no tightening, at its end). */
export function sealRadius(age, R, low = false) {
  if (low) return R * MARK.sealTo;
  const u = clamp01(age / MARK.sealS);
  const e = 1 - (1 - u) * (1 - u) * (1 - u);
  return R * (MARK.sealFrom + (MARK.sealTo - MARK.sealFrom) * e);
}

/** A level that follows its target at most a whole unit per `s` seconds, never in one frame. */
export function easeTo(cur, target, dt, s = CHARGE.easeS) {
  const step = Math.max(0, Number(dt) || 0) / Math.max(1e-3, s);
  if (target > cur) return Math.min(target, cur + step);
  if (target < cur) return Math.max(target, cur - step);
  return cur;
}

/** The charge ring's dots: { lit, frac } for a shown charge 0..1 over n dots (lit whole ones, the next one at frac). */
export function chargeDots(k, n = CHARGE.dots, out = { lit: 0, frac: 0 }) {
  const v = clamp01(k) * n;
  out.lit = Math.min(n, Math.floor(v + 1e-9));
  out.frac = out.lit >= n ? 0 : v - out.lit;
  return out;
}

/** The ring is shown in mode 'play' with the rules on, while a run plays (not in a take, not in theater). */
export function chargeShown(cut) {
  return !!(cut && cut.flowOn && !cut.theater && !cut.recording && cut.phase === 'play');
}
