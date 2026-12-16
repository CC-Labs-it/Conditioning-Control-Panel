/* Earned button feedback. One spring per button, bounded sparks, no game RNG or extra payouts. */
import { btnCenter, spawnPooled, drop } from './fx.js';
import { LITE } from '../../perf.js';

const springs = new WeakMap();
const sparks = new WeakMap();
const watched = new WeakSet();

function watchMotion(ctx) {
  if (watched.has(ctx)) return;
  watched.add(ctx);
  const stop = () => {
    if (!ctx.gentle) return;
    const el = ctx.button.el;
    springs.get(el)?.animation.cancel();
    for (const a of sparks.get(el)?.animations || []) a.cancel();
  };
  ctx.on('resume', stop);
  ctx.frame(stop);
}

/* Hectic-run round (2026-11-30, handoff-1130/tc-beta-perf lane A): a new spring starts where the running one stands.
 * That was read with getComputedStyle on every tap, which made the browser finish style on the spot inside the press;
 * the spring's own keyframes at its eased progress (getComputedTiming, no style read) give the same scale. */
function springScale(state) {
  let p = null;
  try { p = state.animation.effect?.getComputedTiming?.().progress; } catch { p = null; }
  if (p == null || !Number.isFinite(p)) return [1, 1];
  const keys = state.keys;
  let i = 1;
  while (i < keys.length - 1 && p > keys[i][2]) i++;
  const [ax, ay, ao] = keys[i - 1], [bx, by, bo] = keys[i], f = bo > ao ? (p - ao) / (bo - ao) : 1;
  return [ax + (bx - ax) * f, ay + (by - ay) * f];
}

export function buttonImpulse(ctx, amount = 1, hero = false) {
  watchMotion(ctx);
  const el = ctx.button.el, previous = springs.get(el), now = ctx.state.clock;
  if (ctx.gentle) { previous?.animation.cancel(); return; }
  if (!hero && previous?.heroUntil > now) return;
  const [sx, sy] = previous ? springScale(previous) : [1, 1];
  previous?.animation.cancel();
  const a = Math.min(1.8, amount);
  // [scale x, scale y, offset] of each keyframe, kept so the next tap can read where this spring stands
  const keys = [[sx, sy, 0], [1 + .09 * a, 1 - .13 * a, .13], [1 - .025 * a, 1 + .045 * a, .52], [1, 1, 1]];
  const animation = ctx.anim(el, keys.map(([x, y, offset], k) => (k && k < keys.length - 1 ? { scale: `${x} ${y}`, offset } : { scale: `${x} ${y}` })),
    { duration: hero ? 360 : 230, easing: 'cubic-bezier(.2,.8,.3,1)' });
  const state = { animation, keys, heroUntil: hero ? now + 160 : 0 };
  springs.set(el, state);
  const clear = () => { if (springs.get(el) === state) springs.delete(el); };
  animation.finished?.then(clear, clear);
}

/** Contact sparks use their own sequence so decoration never changes the next lucky roll. */
export function contactSparks(ctx, event = {}, hero = false) {
  watchMotion(ctx);
  if (ctx.gentle || (event.auto && !hero)) return;
  const el = ctx.button.el, now = ctx.state.clock;
  let state = sparks.get(el);
  if (!state) { state = { live: 0, last: -Infinity, serial: 0, animations: new Set() }; sparks.set(el, state); }
  if (!hero && now - state.last < 100) return;
  state.last = now;
  const c = Number.isFinite(event.x) && Number.isFinite(event.y) ? event : btnCenter(ctx);
  const count = Math.min(hero ? (event.auto ? 7 : LITE ? 10 : 18) : LITE ? 3 : 4, (LITE ? 16 : 32) - state.live);
  const phase = ++state.serial * 2.39996;
  for (let i = 0; i < count; i++) {
    const angle = phase + i * Math.PI * 2 / count;
    const reach = (hero ? 62 : 19) + ((i * 13 + state.serial * 7) % (hero ? 52 : 17));
    const size = hero ? 4 + i % 4 : 3 + i % 2;
    const d = spawnPooled(ctx, `width:${size}px;height:${size}px;background:var(${i % 3 ? '--accent' : '--accent-2'});border-radius:${i % 2 ? '50%' : '1px'};`);   // the tap pool (fx.js)
    d.dataset.tapSpark = hero ? 'lucky' : 'tap';
    state.live++;
    const a = ctx.anim(d, [
      { transform: `translate(${c.x}px,${c.y}px) scale(.5)`, opacity: 0 },
      { transform: `translate(${c.x + Math.cos(angle) * reach * .3}px,${c.y + Math.sin(angle) * reach * .3}px) scale(1)`, opacity: .9, offset: .18 },
      { transform: `translate(${c.x + Math.cos(angle) * reach}px,${c.y + Math.sin(angle) * reach + (hero ? 18 : 7)}px) rotate(${i * 45}deg) scale(.2)`, opacity: 0 },
    ], { duration: hero ? 620 : 360, easing: 'ease-out' });
    state.animations.add(a);
    let done = false;
    a.onfinish = a.oncancel = () => { if (done) return; done = true; delete d.dataset.tapSpark; drop(d); state.live--; state.animations.delete(a); };
  }
}

/** Round ten (owner: "if I spam it i dont see the rapid clicks on time"): two presses closer than this share one click.
 *  40 ms lets every press through up to 25 a second; it was 100, which dropped every other press at 12 a second. */
export const TAP_SOUND_GAP_MS = 40;
/** The sound unlock owns this phrase. Silence or a break starts a new little sentence.
 *  now = the game clock (it moves once a frame, so two presses in one long frame read 0 ms apart); real = the page's own
 *  clock, which does move between them. The gap is the larger of the two, so a slow frame never swallows a press. */
export function createTapPhrase({ real = () => globalThis.performance?.now?.() ?? NaN } = {}) {
  const notes = [3, 5, 6, 8, 6, 5, 3, 1];
  let last = -Infinity, lastBody = -Infinity, lastReal = -Infinity, step = 0, taps = 0;
  return {
    tap(now, auto = false) {
      if (auto) return null;
      const r = real();
      const gap = Math.max(now - lastBody, Number.isFinite(r) ? r - lastReal : -Infinity);
      if (gap < TAP_SOUND_GAP_MS) return null;
      lastBody = now; lastReal = Number.isFinite(r) ? r : -Infinity;
      if (now - last > 1100) { step = 0; taps = 0; }
      last = now;
      const note = taps++ % 4 === 0 ? notes[step++ % notes.length] : null;
      return { note, gain: .18 };
    },
    reset() { last = lastBody = lastReal = -Infinity; step = taps = 0; },
  };
}
