/* ============================================================================
 * dome/core/turn.js - looking round turns the room (wave 2, lane T, item 7).
 * Pure, no three.js and no DOM: node tests import it bare, core/boot.js drives it.
 *
 * Two ways to turn the view, both slow and eased in and out:
 *   - the gaze turn: with the head turned past a dead zone (DEAD_DEG from the
 *     body's forward), the room comes round toward what he looks at, faster the
 *     further he looks and capped slow (the option `turn`: off, slow, faster).
 *     Pitch never turns anything: the rate fades out as the gaze climbs toward
 *     the pole, where a yaw means nothing. It stops once the head is back
 *     inside the dead zone, so following a tile as it comes round settles it
 *     in front of him.
 *   - the left stick: pushed left or right it turns the view at a rate that
 *     follows the push; a push that is mostly up or down is the page turn and
 *     never turns the view.
 *
 * WHAT TURNS: the world group (dome/core/boot.js), about its own pole, inside
 * the tilt: world.rotation = (tilt, -yaw, 0) in three.js 'XYZ' order, so the
 * matrix is Rx(tilt) * Ry(-yaw). Everything of the room hangs under the world
 * group and every lane already reads the head, the hands and the rays through
 * the world group's matrices each frame (the tilt made them), so the gaze test,
 * the ray targets, the swap, the page wave, the bubbles, the dust round the
 * hands, the pop points and the placed sounds all follow it with no change. The
 * rig is never turned: the head, the controllers, the hands, the menu, the
 * payload anchor, the hand trails and the audio listener live in the rig, they
 * belong to the body, and they stay where the body is. The tilt still tips the
 * dome back about the body's own left-right axis after any turn, which a turned
 * rig would have broken (a tilt about a turned axis is a roll).
 *
 * The body's forward is the rig's -Z, which is where the head faced when the
 * session began (the 'local' reference space; a recenter on the headset resets
 * it). The gaze is measured in the body's frame tipped back by the tilt, so
 * lying down and looking up reads as looking straight ahead.
 *
 * Signs: `yaw` is the view's turn in radians in the head's own yaw sense
 * (positive turns the view to the left), the world group turns by -yaw.
 *
 * Wave 6, the low motion setting (core/motion.js): in `low` nothing turns the
 * view on its own, so the gaze turn is refused whatever the `turn` option says
 * (the option keeps its stored value and counts again in `full`), and the left
 * stick, which is his own hand, turns in STEPS: one flick turns the view by
 * STEP.deg behind the same short dip to dark the tilt uses (core/dip.js), the
 * world placed again while the view is dark, in place of a glide. turnPlan()
 * says which; flickStep() is what one flick asks for. A switch while the view
 * glides eases the glide down (the turn's own easing), never a jolt.
 * ==========================================================================*/

export const DEG = Math.PI / 180;
export const TURN_CHOICES = Object.freeze(['off', 'slow', 'faster']);
export const TURN_DEFAULT = 'slow';

export const GAZE = Object.freeze({
  deadDeg: 25,        // inside this from the body's forward nothing turns
  spanDeg: 35,        // past the dead zone by this much the rate reaches its cap (60 degrees out)
  capDeg: Object.freeze({ off: 0, slow: 20, faster: 30 }),   // degrees a second at most
  pitchFullDeg: 45,   // the gaze turn runs at full strength up to this pitch ...
  pitchZeroDeg: 70,   // ... and has faded to nothing here
  tau: 0.28,          // s, each of the two easing stages (an S-curve in and out, about 0.6 s)
});

export const STICK = Object.freeze({
  dead: 0.2,          // the stick's own slack
  capDeg: 40,         // degrees a second at a full push
  power: 1.6,         // the response curve: a light push turns gently
  lockSpan: 0.25,     // a push whose up/down part comes within this of its sideways part turns less, then not at all
  tau: 0.12,          // s, each easing stage
});

/** Wave 6, low motion: one flick of the left stick turns the view by this much, behind the dip to dark. */
export const STEP = Object.freeze({ deg: 30, maxQueued: 2 });

/** What turns the view under a motion choice: { gaze: may the gaze turn run, stick: 'glide' | 'step' }. */
export function turnPlan(motion = 'full') {
  return motion === 'low' ? { gaze: false, stick: 'step' } : { gaze: true, stick: 'glide' };
}

/**
 * The view's yaw change (rad, + to the left) one stick flick asks for under a motion choice: in `low`, the left
 * stick's left or right (unless the left hand holds the menu, whose stick is the menu's) turns by STEP.deg, the push
 * to the right turning the view right (a negative yaw); anything else, and everything in `full`, asks for 0.
 */
export function flickStep(e, menuHand, motion = 'full') {
  if (turnPlan(motion).stick !== 'step' || !e || e.hand !== 'left' || menuHand === 'left') return 0;
  if (e.dir === 'left') return STEP.deg * DEG;
  if (e.dir === 'right') return -STEP.deg * DEG;
  return 0;
}

const REST = 0.1 * DEG;   // rad/s: under this, with nothing wanted, the turn has come to rest
const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : v);
export const smoothstep = (u) => { const t = clamp01(u); return t * t * (3 - 2 * t); };
export const wrapAngle = (a) => Math.atan2(Math.sin(a), Math.cos(a));

/**
 * The head's forward (a unit vector in the rig, three.js -Z forward) seen from the body tipped back by `tilt`:
 * { yaw, level }, yaw positive to the left, level = the cosine of the pitch (1 level, 0 straight up or down).
 */
export function bodyGaze(fx, fy, fz, tilt = 0, out = { yaw: 0, level: 1 }) {
  const c = Math.cos(tilt), s = Math.sin(tilt);
  const x = fx, z = -fy * s + fz * c;   // Rx(-tilt) applied to the forward (its y is not needed)
  out.level = Math.min(1, Math.hypot(x, z));
  out.yaw = out.level > 1e-6 ? Math.atan2(-x, -z) : 0;
  return out;
}

/** 1 while the gaze is near level, fading to 0 as it climbs (or drops) toward the pole. */
export function pitchWeight(level) {
  const pitch = Math.acos(clamp01(level)) / DEG;
  return 1 - smoothstep((pitch - GAZE.pitchFullDeg) / (GAZE.pitchZeroDeg - GAZE.pitchFullDeg));
}

/** The gaze turn's wanted rate in rad/s for a head yaw (rad, from the body's forward) and level, by option. */
export function gazeRate(yaw, level, mode = TURN_DEFAULT) {
  const cap = GAZE.capDeg[mode] || 0;
  if (!cap) return 0;
  const ex = Math.abs(yaw) / DEG - GAZE.deadDeg;
  if (ex <= 0) return 0;
  return Math.sign(yaw) * cap * DEG * smoothstep(ex / GAZE.spanDeg) * pitchWeight(level);
}

/** The left stick's wanted rate in rad/s: pushed right (x > 0) turns the view right (a negative yaw rate). */
export function stickRate(x, y) {
  const ax = Math.abs(+x || 0), ay = Math.abs(+y || 0);
  if (ax <= STICK.dead) return 0;
  const lock = clamp01((ax - ay) / STICK.lockSpan);
  if (lock <= 0) return 0;
  const u = Math.min(1, (ax - STICK.dead) / (1 - STICK.dead));
  return -Math.sign(x) * STICK.capDeg * DEG * Math.pow(u, STICK.power) * lock;
}

/**
 * Whether a stick flick still goes on to the dome's 'stick' event: the left stick's left and right belong to the
 * turn, unless the left hand holds the menu, whose stick drives the menu. Everything else passes.
 */
export function flickPasses(e, menuHand) {
  if (!e) return false;
  if (e.hand === 'left' && (e.dir === 'left' || e.dir === 'right')) return menuHand === 'left';
  return true;
}

/** The world group's Euler angles ('XYZ') for a tilt and a view yaw: about its own pole, inside the tilt. */
export function worldEuler(tilt, yaw, out = { x: 0, y: 0, z: 0 }) {
  out.x = tilt; out.y = -yaw; out.z = 0;
  return out;
}

/**
 * The turn as a pure stepper.
 *   const t = createTurn();
 *   t.step(dt, { fwd: {x,y,z} | null, tilt, stick: {x,y} | null, gazeOk, stickOk, mode }) -> yaw
 * gazeOk / stickOk false make that source want nothing (the rate still eases down, never a jolt).
 */
export function createTurn() {
  const g = { yaw: 0, level: 1 };
  const s = { yaw: 0, rate: 0, r1: 0, want: 0, by: null, gazeYaw: 0, gazeWant: 0, stickWant: 0 };
  function step(dt, inp = {}) {
    const d = Math.max(0, Math.min(0.1, +dt || 0));
    let gw = 0, sw = 0;
    if (inp.stickOk && inp.stick) sw = stickRate(inp.stick.x, inp.stick.y);
    if (inp.fwd) {
      bodyGaze(inp.fwd.x, inp.fwd.y, inp.fwd.z, inp.tilt || 0, g);
      s.gazeYaw = g.yaw;
      if (inp.gazeOk) gw = gazeRate(g.yaw, g.level, inp.mode || TURN_DEFAULT);
    }
    s.gazeWant = gw; s.stickWant = sw;
    // a held stick takes over from the gaze; the easing is the stick's while it holds and the gaze's after
    const stick = sw !== 0;
    s.want = stick ? sw : gw;
    if (stick) s.by = 'stick'; else if (gw !== 0) s.by = 'gaze';
    const tau = s.by === 'stick' ? STICK.tau : GAZE.tau;
    const k = d > 0 ? 1 - Math.exp(-d / tau) : 0;
    s.r1 += (s.want - s.r1) * k;
    s.rate += (s.r1 - s.rate) * k;
    if (s.want === 0 && Math.abs(s.r1) < REST && Math.abs(s.rate) < REST) { s.r1 = 0; s.rate = 0; s.by = null; }
    s.yaw = wrapAngle(s.yaw + s.rate * d);
    return s.yaw;
  }
  return {
    step,
    get yaw() { return s.yaw; },
    get rate() { return s.rate; },
    get turning() { return s.rate !== 0; },
    state: s,
    /** Wave 6: turn the view by `rad` at once (a step, applied while the view is dark); any glide stops. */
    snap(rad) {
      const r = Number(rad) || 0;
      s.yaw = wrapAngle(s.yaw + r);
      s.rate = 0; s.r1 = 0; s.want = 0; s.by = 'step';
      return s.yaw;
    },
    reset() { s.yaw = 0; s.rate = 0; s.r1 = 0; s.want = 0; s.by = null; s.gazeWant = 0; s.stickWant = 0; },
  };
}
