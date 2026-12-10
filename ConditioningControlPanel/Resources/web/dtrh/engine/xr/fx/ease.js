/* ============================================================================
 * engine/xr/fx/ease.js - the comfort rules and the small maths every headset
 * payload effect shares (game/xrPayload.js).
 *
 * COMFORT. A headset puts an effect on both eyes at once and the player cannot
 * look away from it, so the flat page's harder edges are softened here, in one
 * place: nothing rises faster than COMFORT.minRiseMs (the app's Gentle Visuals
 * floor of 300 ms), nothing repeats faster than COMFORT.maxCycleHz (three times a
 * second), and every value an effect shows goes through an eased channel, so a
 * fresh pop over a live one moves on from where the value is instead of jumping.
 *
 * LAYOUT. The DOM lays the payload layer out in vw / vh on a flat screen. The
 * headset has no screen, so SCREEN names the patch of view straight ahead that
 * stands in for one (about 64 by 38 degrees, the shape of a 16:9 monitor seen
 * from a desk), and screenToAngles() turns a DOM position into an azimuth and
 * elevation on that patch. placeFacing() then hangs a quad on a sphere round its
 * parent's origin, facing it, without allocating anything.
 *
 * Nothing here imports three; every function is plain maths so node tests can
 * prove the floors.
 * ==========================================================================*/

export const COMFORT = Object.freeze({
  minRiseMs: 300,      // no wash, picture or word reaches full strength faster than this
  maxCycleHz: 3,       // nothing repeats faster than three times a second
});

/** The patch of view that stands in for the flat screen, in degrees. */
export const SCREEN = Object.freeze({ hSpanDeg: 64, vSpanDeg: 38 });

const DEG = Math.PI / 180;

/** A rise time with the comfort floor under it. */
export function rise(ms) {
  const v = Number(ms);
  return Math.max(COMFORT.minRiseMs, Number.isFinite(v) ? v : 0);
}

/** The CSS 'ease'-like curve the session fade uses (smoothstep). */
export function smooth(u) {
  if (u <= 0) return 0;
  if (u >= 1) return 1;
  return u * u * (3 - 2 * u);
}

export const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : v);

/** An eased value: moves from `from` to `to` over `dur` ms starting at `t0` (ms on any clock). */
export function createChannel(value = 0) {
  return { from: value, to: value, t0: 0, dur: 0 };
}
/** The channel's value at `now`. */
export function channelAt(ch, now) {
  if (!(ch.dur > 0)) return ch.to;
  const u = (now - ch.t0) / ch.dur;
  if (u >= 1) return ch.to;
  if (u <= 0) return ch.from;
  return ch.from + (ch.to - ch.from) * smooth(u);
}
/** Ease the channel toward `to` over `dur` ms from wherever it is now (never a jump). */
export function channelTo(ch, to, now, dur) {
  ch.from = channelAt(ch, now);
  ch.to = to;
  ch.t0 = now;
  ch.dur = Math.max(0, Number(dur) || 0);
  return ch;
}
/** Settle a channel at a value with no ease (only for state that is not on screen). */
export function channelSet(ch, v) {
  ch.from = v; ch.to = v; ch.dur = 0;
  return ch;
}
/** True while the channel is still moving at `now`. */
export function channelMoving(ch, now) {
  return ch.dur > 0 && now - ch.t0 < ch.dur && ch.from !== ch.to;
}

/** Opacity of something `age` ms into a `life` ms life with in / out spans (0 outside the life). */
export function lifeAlpha(age, life, inMs, outMs) {
  if (age < 0 || age >= life) return 0;
  let a = 1;
  if (age < inMs) a = smooth(age / Math.max(1, inMs));
  const left = life - age;
  if (left < outMs) a = Math.min(a, smooth(left / Math.max(1, outMs)));
  return a;
}

/**
 * A short DOM blip stretched to the comfort floor: the life the headset gives an
 * effect the DOM shows for `domMs`, with at least minRiseMs in and out and a
 * visible hold between them.
 */
export function comfortLife(domMs, holdMs = 300) {
  const inMs = COMFORT.minRiseMs, outMs = COMFORT.minRiseMs;
  return { life: Math.max(Number(domMs) || 0, inMs + outMs + holdMs), inMs, outMs };
}

/** The longest period a repeating motion may have its cycles squeezed into: cycles per second capped. */
export function capCycles(cycles, periodMs) {
  const per = Math.max(1, Number(periodMs) || 1) / 1000;
  const most = Math.floor(COMFORT.maxCycleHz * per);
  return Math.max(0, Math.min(cycles | 0, Math.max(most, 0)));
}

/** A DOM position (fractions of the viewport, 0..1, x right, y down) as degrees round the view's centre. */
export function screenToAngles(xFrac, yFrac, out) {
  out.az = (xFrac - 0.5) * SCREEN.hSpanDeg;
  out.el = (0.5 - yFrac) * SCREEN.vSpanDeg;
  return out;
}
/** A size in vmin (the DOM's fraction of the short side, 0..1) as degrees of view. */
export function vminToDeg(f) { return f * SCREEN.vSpanDeg; }
/** Metres an angle of `deg` spans at distance `d`. */
export function spanAt(deg, d) { return 2 * d * Math.tan((deg * DEG) / 2); }

/**
 * Hang an object on a sphere round its parent's origin, facing that origin: az (degrees, + right),
 * el (degrees, + up), distance d (never nearer than 0.6 m), with an optional roll (degrees).
 * Writes position and rotation in place; no allocation.
 */
export function placeFacing(obj, az, el, d, rollDeg = 0) {
  const dist = Math.max(0.6, d);
  const a = az * DEG, e = el * DEG;
  obj.position.set(dist * Math.cos(e) * Math.sin(a), dist * Math.sin(e), -dist * Math.cos(e) * Math.cos(a));
  obj.rotation.order = 'YXZ';
  obj.rotation.set(e, -a, rollDeg * DEG);
  return obj;
}
