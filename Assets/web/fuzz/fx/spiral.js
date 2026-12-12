/* ============================================================================
 * fx/spiral.js - the background spiral. Every spiral in CCP comes from the
 * Loom, imported, never forked (owner rule): this file only drives
 * arcademy/engine/loom/loomSpiral.js on a canvas. The Loom's motion is a pure
 * rotation, so it draws one frame and turns the canvas, 30 fps, and holds still
 * when Gentle, photosafe or OS reduced motion is on. Redrawing every frame cost
 * more than the rest of the late game's scripts together.
 *
 * Pass ctx and it follows the run: ctx.palette()'s colours, Spiral Colours and
 * Spiral Shapes, all through fx/spiral-bus.js, which paints this same canvas
 * only while something is actually changing.
 * ==========================================================================*/

import { drawSpiral, loopSpanRad, normalizeParams } from '../../arcademy/engine/loom/loomSpiral.js';
import { spiralBus } from './spiral-bus.js';
import { isLighter, isShmPaced } from '../ui/perf.js';

export const FPS_CAP = 30;
const BACKING_MAX = 1024;   // canvas pixels: it is stripes, and a phone pays for every one
const DRAW_SIZE = 2048;     // the Loom's rings follow the size it is told, so a small canvas still gets fine rings
const COVER = 1.42;         // a turning square still covers the page
const SPEED_EASE_S = 0.25;  // a new turning speed settles over about this long instead of jumping

/** manual: the caller drives it from ctx.frame with step(dt), so the page keeps one shared rAF and pause stops it. */
export function createSpiral(canvas, { reduced = false, manual = false, ctx = null } = {}) {
  const g = canvas.getContext('2d', { alpha: false });
  let params = normalizeParams({ arms: 4, turns: 2, style: 'log', duty: 0.5, speed: 2, colors: ['#ff69b4'], bg: '#14060f' });
  let on = false, still = reduced, phase = 0, angle = 0, speed = 1, shownSpeed = 1, pulse = 0, last = 0, size = 0, busSpent = 0, shown = '';
  const base = canvas.style.transform || '';
  canvas.style.willChange = 'transform';

  function paint(at = 0) {
    if (!size) return;
    if (canvas.width !== size) canvas.width = canvas.height = size;
    if (site) {
      const s = site.still();
      params = normalizeParams({ ...params, colors: s.colors, bg: s.bg });
      if (site.stillOnField(at)) return;
    }
    g.setTransform(1, 0, 0, 1, 0, 0);
    g.scale(size / DRAW_SIZE, size / DRAW_SIZE);
    drawSpiral(g, DRAW_SIZE, { ...params, direction: 1 }, at);
    g.setTransform(1, 0, 0, 1, 0, 0);
  }

  const site = ctx ? spiralBus.site(ctx, canvas, g, {
    label: 'page',
    warm: !ctx.hosted,
    ground: null,
    rates: { morph: 30, hold: 24, drift: 8, fade: 15 },
    /* The copy out of the field is what costs, and it goes with the area: bounded to 512 (384 lighter) so SHM copy cost stays low. */
    liveMax: Math.min(isLighter() ? 384 : 512, Math.ceil(Math.max(window.innerWidth, window.innerHeight) * 0.8 * Math.min(2, window.devicePixelRatio || 1))),
    paintStill: (at) => paint(at),
  }) : null;

  function fit() {
    const dpr = Math.min(isLighter() ? 1 : 1.5, window.devicePixelRatio || 1);
    const maxBacking = site ? (isLighter() ? 512 : 768) : BACKING_MAX;
    const s = Math.min(maxBacking, Math.ceil(Math.max(window.innerWidth, window.innerHeight) * 1.1 * dpr));
    if (s === size) return;
    size = s;
    if (site?.live) return;
    canvas.width = canvas.height = s;
    paint(site ? ((site.phase % 1) + 1) % 1 : 0);
  }
  window.addEventListener('resize', fit);
  fit();

  /* The turn moves on EVERY frame (owner 2026-11-08, "the main spiral kinda jitters"): stepped at 30 a second on a 60 Hz rAF it
   * landed every 2nd or 3rd frame in an uneven 2,3,2,3 beat (measured: 238 updates in 599 frames), which reads as judder.
   * Writing a transform is compositor work; only the bus's repaints stay capped. The angle is integrated and wraps at a whole
   * turn, so a wrap is invisible whatever shape the bus is painting (one loop span is only seamless for the plain spiral), and a
   * new speed (a tap's kick, Faster Spiral's steps) eases in instead of lurching. */
  /* Phone heat: when the page steps at 30 (ui/app.js), the frames between steps call glide(dt), which only turns.
   * The next step(dt) brings the whole time since the last step, so it turns by what is left and runs the bus once. */
  let ahead = 0, turnSpent = 0;
  function draw(dt, turnDt = dt) {
    if (site) {
      if (isLighter() || isShmPaced()) {
        turnSpent += turnDt;
        const turnGap = 1 / (isLighter() ? 10 : 15) - 0.002;
        if (turnSpent >= turnGap) { turn(Math.min(0.25, turnSpent)); turnSpent = 0; }
      } else {
        turnSpent = 0;
        turn(turnDt);
      }
      busSpent += dt;
      if (busSpent >= 1 / FPS_CAP - 0.002) { site.speed = shownSpeed; site.frame(Math.min(0.1, busSpent)); busSpent = 0; }
    } else {
      turn(turnDt);
    }
  }
  function turn(dt) {
    shownSpeed += (speed - shownSpeed) * (1 - Math.exp(-dt / SPEED_EASE_S));
    if (!still) {
      phase = (phase + dt * 0.08 * shownSpeed) % 1;
      angle = (angle + (params.direction ?? 1) * dt * 0.08 * shownSpeed * loopSpanRad(params)) % (Math.PI * 2);
    }
    pulse = Math.max(0, pulse - dt * 2);
    const next = `${base} rotate(${angle.toFixed(5)}rad) scale(${(COVER * (1 + pulse * 0.03)).toFixed(4)})`;
    if (next !== shown) { shown = next; canvas.style.transform = next; }
  }

  function frame(now) {
    if (!on) return;
    requestAnimationFrame(frame);
    const dt = Math.min(0.1, (now - last) / 1000);
    last = now;
    draw(dt);
  }

  const api = {
    show() { if (on) return; on = true; last = performance.now(); canvas.classList.add('on'); if (manual) gliders.add(api); else requestAnimationFrame(frame); },
    hide() { on = false; ahead = 0; gliders.delete(api); canvas.classList.remove('on'); },
    /** One step a frame: the turn moves every frame, the bus repaints at most FPS_CAP times a second. */
    step(dt) {
      if (!on) return;
      const d = Math.min(0.1, Math.max(0, dt));
      const t = Math.max(0, d - ahead);
      ahead = 0;
      draw(d, t);
    },
    /** A frame between two steps (phone heat): turn only, no bus paint, no unlock work. */
    glide(dt) {
      if (!on || !manual || !(dt > 0) || ahead > 0.1) return;
      ahead += dt;
      turn(dt);
    },
    faster(mul) { speed = mul; },
    beat() { pulse = 1; },
    setStill(v) { still = !!v; },
    /** With ctx the palette holds the colours, so this is only for a spiral made without one. */
    recolour(colors) { if (site) return; params = normalizeParams({ ...params, colors }); paint(); },
    dispose() { on = false; gliders.delete(api); window.removeEventListener('resize', fit); site?.remove(); },
    get on() { return on; },
  };
  return api;
}

/* Every shown manual spiral. ui/app.js turns them on the frames it does not step (phone heat, ui/perf.js HEAT.loopFps). */
const gliders = new Set();
/** dt in seconds of game time since the last frame. */
export function glideSpirals(dt) { for (const s of gliders) s.glide(dt); }
