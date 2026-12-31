/* ============================================================================
 * dome/cut/sync/lag.js - the eye waits for the ear (lane MUSIC, round 2).
 * Pure but for the AudioContext it is handed; node tests drive it with stubs.
 *
 * The track's sound goes from the <video> through Web Audio to the speakers or
 * the headset, and reaches the ear later than the frame is drawn: the element
 * plays its media time now, Web Audio adds its own buffer (baseLatency) and the
 * device its output path (outputLatency). Racing Thoughts reads its music clock
 * as "the context time less the output path" (glassroad/audio/music.js); here
 * the clock is the video's, so everything the EYE sees is read at
 *
 *     eye time = cut.time() - lag
 *
 * The lag, in milliseconds, comes from (first that is there):
 *   1. the address knob ?lag=<ms> (never saved),
 *   2. the headset picker's slider `lag` once the owner has moved it (the kit
 *      saves it on the device, so his tuning by ear stays),
 *   3. auto: outputLatency + baseLatency of the page's AudioContext, read again
 *      every second (a Quest's output path is only known once sound runs).
 * The owner tunes it with ?beatmark=2: CCP's pop ticks on the beat through the
 * same sound path as the music, and the dot is drawn on the eye time, so when
 * the dot swells exactly as the tick is heard, the lag is right.
 * ==========================================================================*/

export const LAG = Object.freeze({ min: -100, max: 400, step: 10, readEveryS: 1 });

const clamp = (v, a, b) => (v < a ? a : v > b ? b : v);

/** outputLatency + baseLatency of a context in whole ms (each 0 when the browser does not give it). Pure. */
export function autoLagMs(ctx) {
  if (!ctx) return 0;
  const o = Number(ctx.outputLatency), b = Number(ctx.baseLatency);
  return Math.round(((Number.isFinite(o) && o > 0 ? o : 0) + (Number.isFinite(b) && b > 0 ? b : 0)) * 1000);
}

/** ?lag=<ms> as a number inside LAG's range, or null. Pure. */
export function lagFromAddress(params) {
  if (!params || typeof params.get !== 'function' || !params.has('lag')) return null;
  const raw = params.get('lag');
  if (raw == null || raw === '' || raw === 'auto') return null;
  const v = Number(raw);
  return Number.isFinite(v) ? clamp(v, LAG.min, LAG.max) : null;
}

/**
 * createLag({ params, switches, ctx }) -> { get s(), get ms(), get source, frame(dt), dispose() }
 * switches: the kit's (range, rangeValue, onRange), or null. ctx: a function returning the AudioContext (or null).
 */
export function createLag({ params = null, switches = null, ctx = () => null } = {}) {
  const fromUrl = lagFromAddress(params);
  let auto = autoLagMs(ctx());
  let owner = null;           // a value the owner chose on the slider
  let since = 0;
  let off = null;
  if (switches && typeof switches.range === 'function') {
    const v = switches.range('lag', { min: LAG.min, max: LAG.max, step: LAG.step, fallback: clamp(Math.round(auto / LAG.step) * LAG.step, LAG.min, LAG.max), label: 'sound lag (ms)' });
    // a saved value differs from the measured one only when the owner set it; equal means "auto, as measured"
    if (Number.isFinite(v) && Math.abs(v - Math.round(auto / LAG.step) * LAG.step) > 1e-6) owner = v;
    if (typeof switches.onRange === 'function') off = switches.onRange('lag', (val) => { if (Number.isFinite(val)) owner = val; });
  }
  const st = {
    get ms() { return fromUrl != null ? fromUrl : owner != null ? owner : auto; },
    get s() { return st.ms / 1000; },
    get source() { return fromUrl != null ? 'address' : owner != null ? 'slider' : 'auto'; },
    get autoMs() { return auto; },
    frame(dt) {
      since += Math.max(0, dt || 0);
      if (since >= LAG.readEveryS) { since = 0; auto = autoLagMs(ctx()); }
    },
    dispose() { if (off) off(); },
  };
  return st;
}
