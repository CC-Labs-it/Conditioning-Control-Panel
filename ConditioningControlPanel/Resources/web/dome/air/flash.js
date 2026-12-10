/* ============================================================================
 * dome/air/flash.js - the one-frame screen flash on a subliminal (lane B,
 * wave 3, family `effects`, option `subflash`: on | off, default on).
 *
 * The owner after wave 2: "the subliminals should be noticeable, even flashing
 * the screen for a second (option toggle to have the screen flash for a frame
 * on the subliminals)". On a subliminal's first frame the whole view washes a
 * soft pink-white for exactly ONE rendered frame (11 ms at 90 Hz), under the
 * word or picture so the subliminal itself stays readable on that frame.
 *
 * Comfort: it asks engine/xr/comfort.js allowFlash(1) first (it covers the whole
 * view, so it is a large-area change and counts toward the three a second); a
 * refused one is skipped and counted, never queued. In gentle mode (the
 * `subframes` option `gentle`, or the page's motion level below full) it is
 * never a one-frame flash: it becomes a slow soft swell (an in of 450 ms and an
 * out of 700 ms, both above the 300 ms floor, at a third of the peak), and under
 * motion `off` nothing at all. It stands down with the room's dim
 * (1 - DIM_K * dome.dim) and with the payload layer's cap while a tile is
 * watched, like every other payload.
 *
 * Cost: ONE small inside-out sphere (12 by 8 segments, under 200 triangles)
 * hung on the head, drawn only on the frame it shows (and through a swell):
 * `visible` is false the rest of the time, so idle it costs no draw call, no
 * fill and no upload. Its program is compiled at mount (warm).
 *
 * Wave 5: its colour is the palette's `pale` (tones.js; trance's is the soft
 * pink-white above), set on setPalette(). A flash is one frame, so it takes the
 * new colour at once: there is nothing on screen to ease.
 * ==========================================================================*/

import { lifeAlpha } from '../../dtrh/engine/xr/fx/index.js';
import { allowFlash } from '../../dtrh/engine/xr/comfort.js';
import { dimFactor } from './curves.js';
import { tone } from './tones.js';

export const FLASH_CHOICES = Object.freeze(['on', 'off']);
export const FLASH_DEFAULT = 'on';
export const FLASH = Object.freeze({
  color: 0xffe4f1,          // soft pink-white
  peak: 0.55,               // the one frame's strength over the view (normal blending)
  swellPeak: 0.18,          // gentle: a third of it
  swellInMs: 450,
  swellOutMs: 700,
  radius: 0.3,              // m, round the eyes, inside every other surface
  dimK: 0.5,
  renderOrder: 14,          // over the tiles, washes and spiral; under the subliminal (15)
});

/**
 * What a subliminal's flash does: 'frame' (exactly one frame), 'swell' (gentle) or 'none'.
 * subflash = the option's value, gentle = the subliminal shows gently, motion = the page's motion level.
 */
export function flashPlan(subflash, gentle, motion = 'full') {
  if (String(subflash || FLASH_DEFAULT).toLowerCase() === 'off') return 'none';
  if (motion === 'off') return 'none';
  if (gentle || motion !== 'full') return 'swell';
  return 'frame';
}

/** The swell's alpha (0..1 of swellPeak) at `ms` after it starts. */
export function swellAlpha(ms) {
  return lifeAlpha(ms, FLASH.swellInMs + FLASH.swellOutMs, FLASH.swellInMs, FLASH.swellOutMs);
}

/**
 * createFlash({ THREE, xr, now?, allow? }) -> { mesh, warm(scene, renderer), trigger(plan), tick(mul, dim), stats(), dispose() }
 * trigger() on the subliminal's first frame, then tick() in that same frame: the frame plan shows on that frame only.
 */
/** The flash's colour for a palette, '#rrggbb' (FLASH.color for trance). */
export function flashColour(pal) { return tone(pal, '#' + FLASH.color.toString(16).padStart(6, '0'), 'pale'); }

export function createFlash({ THREE, xr, now = () => (typeof performance !== 'undefined' ? performance.now() : Date.now()), allow = allowFlash, palette = null }) {
  const geo = new THREE.SphereGeometry(FLASH.radius, 12, 8);
  const material = new THREE.MeshBasicMaterial({ color: flashColour(palette), transparent: true, opacity: 0, side: THREE.BackSide,
    depthTest: false, depthWrite: false, toneMapped: false, fog: false });
  const mesh = new THREE.Mesh(geo, material);
  mesh.name = 'dome-subflash';
  mesh.renderOrder = FLASH.renderOrder;
  mesh.frustumCulled = false;
  mesh.visible = false;
  xr.head.add(mesh);

  const st = { mode: 'none', left: 0, born: 0, shown: 0, swells: 0, refused: 0, skipped: 0, frames: 0 };

  /** Start a flash for a plan; returns true when it will show. */
  function trigger(plan) {
    if (plan !== 'frame' && plan !== 'swell') { st.skipped++; return false; }
    if (!allow(1, now())) { st.refused++; return false; }
    st.mode = plan;
    st.born = now();
    st.left = plan === 'frame' ? 1 : 0;
    if (plan === 'frame') st.shown++; else st.swells++;
    return true;
  }

  /** One rendered frame. mul = the payload layer's cap (half while a tile is watched), dim = dome.dim. */
  function tick(mul = 1, dim = 0) {
    const m = (mul > 0 ? (mul < 1 ? mul : 1) : 0) * dimFactor(FLASH.dimK, dim);
    if (st.mode === 'frame') {
      if (st.left > 0) {
        st.left--;
        material.opacity = FLASH.peak * m;
        mesh.visible = material.opacity > 0.002;
        if (mesh.visible) st.frames++;
        return;
      }
      st.mode = 'none';
    } else if (st.mode === 'swell') {
      const ms = now() - st.born;
      const a = swellAlpha(ms);
      material.opacity = FLASH.swellPeak * a * m;
      mesh.visible = material.opacity > 0.002;
      if (mesh.visible) st.frames++;
      if (ms >= FLASH.swellInMs + FLASH.swellOutMs) st.mode = 'none';
      else return;
    }
    if (mesh.visible) mesh.visible = false;
    material.opacity = 0;
  }

  return {
    mesh, material, trigger, tick,
    setPalette(pal) { material.color.set(flashColour(pal)); },
    warm(scene, renderer) {
      try { if (renderer && renderer.compile && scene && xr.head) renderer.compile(mesh, xr.head, scene); } catch (e) { /* compiled on first use */ }
    },
    busy: () => st.mode !== 'none',
    stats: () => ({ shown: st.shown, swells: st.swells, refused: st.refused, skipped: st.skipped, frames: st.frames }),
    dispose() {
      if (mesh.parent) mesh.parent.remove(mesh);
      try { material.dispose(); } catch (e) { /* ignore */ }
      try { geo.dispose(); } catch (e) { /* ignore */ }
    },
  };
}
