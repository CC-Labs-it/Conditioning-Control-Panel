/* ============================================================================
 * engine/xr/fx/spiral.js - the game's own spirals in the headset.
 *
 * THE SOURCE IS THE GAME'S. game/payloadFx.js picks every spiral through
 * engine/loomSpirals.js (pickSpiral: a live Loom wrapper { loom, params, href }
 * while the Descent's book is set, or a plain gif url), and the seam hands that
 * very pick to the headset. A wrapper is woven here by shared/loomField.js, the
 * same schema-v2 WebGL field and the same composeFrame() (field, then the
 * centrepiece) that race/loomSpiralFx.js uses for the DOM hold: one small GL
 * surface for the whole session (createWeaver), a 256 px square per disc, at
 * most 30 frames a second, and only while a disc is on screen. A url is drawn as
 * a picture and the disc turns slowly, as styles.css spins the gif (14 s a turn
 * for the hold, 34 s for the pinned spiral).
 *
 * COMFORT. A woven spiral's own spin is kept, but a pulse or a centrepiece flash
 * that would repeat faster than three times a second has its cycles cut to the
 * most that fit (the params are copied first: the book's id means the spiral as
 * woven). Under motion 'off' the weave draws one still frame and the disc does
 * not turn.
 *
 * THE DISC. A square quad with a soft round mask (a small gradient alpha map),
 * added onto the scene the way the DOM's mix-blend-mode: screen adds light, in
 * xr.rigLocked straight ahead down the tube: the player falls toward it, and it
 * never rides the face.
 * ==========================================================================*/

import { normalizeParams2, loopMs2, composeFrame, createFieldRenderer } from '../../../shared/loomField.js';
import { capCycles, spanAt } from './ease.js';

export const WEAVE_PX = 256;
export const WEAVE_FRAME_MS = 33;   // at most ~30 redraws a second

function defaultCanvas(w, h) {
  if (typeof document !== 'undefined' && document.createElement) {
    const c = document.createElement('canvas');
    c.width = w; c.height = h;
    return c;
  }
  if (typeof OffscreenCanvas !== 'undefined') return new OffscreenCanvas(w, h);
  throw new Error('xr fx: no canvas available');
}

/** A wrapper's params, copied and made comfortable: no pulse or flash faster than COMFORT.maxCycleHz. */
export function comfortParams(params) {
  const q = normalizeParams2(normalizeParams2(params));   // a deep copy through the normalizer
  const loop = loopMs2(q);
  const most = capCycles(99, loop);   // whole cycles per loop that stay at or under COMFORT.maxCycleHz
  // a pulse or wobble needs at least one whole cycle per loop to stay seamless: none fits, so it goes
  if (most < 1) { q.pulse.amp = 0; q.wobble.amp = 0; }
  else {
    q.pulse.cycles = Math.min(q.pulse.cycles, most);
    q.wobble.cycles = Math.min(q.wobble.cycles, most);
  }
  q.centerpiece.flashCycles = Math.min(q.centerpiece.flashCycles, most);
  q.hueCycles = Math.min(q.hueCycles, most);
  return q;
}

/**
 * The one Loom surface for a session: built on the first live weave, freed by dispose().
 * fieldFactory(canvas) defaults to loomField's createFieldRenderer; it may return null (no WebGL),
 * and then supported() turns false and callers draw the wrapper's gif floor instead.
 */
export function createWeaver({ createCanvas = defaultCanvas, fieldFactory = createFieldRenderer } = {}) {
  let glc = null, field = null, lost = false;
  let onLost = null;
  function ensure() {
    if (field) return field;
    if (lost) return null;
    try {
      glc = createCanvas(WEAVE_PX, WEAVE_PX);
      field = fieldFactory(glc);
    } catch (e) { field = null; }
    if (!field) { lost = true; glc = null; return null; }
    if (glc && glc.addEventListener) {
      onLost = (ev) => { try { if (ev && ev.preventDefault) ev.preventDefault(); } catch (e) { /* ignore */ } lost = true; field = null; };
      glc.addEventListener('webglcontextlost', onLost, false);
    }
    return field;
  }
  return {
    supported() { return !lost; },
    /** Draw params q (already comfortParams'd) at loop phase 0..1 into a 2D context of size px. */
    draw(ctx, q, phase, px = WEAVE_PX) {
      const f = ensure();
      if (!f) return false;
      try { composeFrame(ctx, f, q, phase, px, px); return true; }
      catch (e) { lost = true; return false; }
    },
    get live() { return !!field; },
    dispose() {
      if (glc && onLost && glc.removeEventListener) { try { glc.removeEventListener('webglcontextlost', onLost); } catch (e) { /* ignore */ } }
      try {
        const g = field && field.gl;
        const ext = g && g.getExtension ? g.getExtension('WEBGL_lose_context') : null;
        if (ext && ext.loseContext) ext.loseContext();
      } catch (e) { /* ignore */ }
      glc = null; field = null; onLost = null;
    },
  };
}

/** A soft round mask (white centre, clear edge) as a canvas, for alpha maps. inner/outer are radius fractions. */
export function drawRoundMask(canvas, inner, outer) {
  const ctx = canvas.getContext('2d');
  const w = canvas.width, h = canvas.height;
  ctx.clearRect(0, 0, w, h);
  const g = ctx.createRadialGradient(w / 2, h / 2, 0, w / 2, h / 2, w / 2);
  g.addColorStop(0, '#ffffff');
  g.addColorStop(Math.max(0, Math.min(1, inner)), '#ffffff');
  g.addColorStop(Math.max(0, Math.min(1, outer)), '#000000');
  g.addColorStop(1, '#000000');
  ctx.fillStyle = g;
  ctx.fillRect(0, 0, w, h);
  return canvas;
}

/**
 * createSpiralDisc({ THREE, sizeDeg, distanceM, spinSec, alphaMap, geometry, renderOrder, name, createCanvas, weaver, loadImage, motion })
 * Returns { mesh, setSource(src), setOpacity(v), tick(nowMs, dt), release(), dispose(), state }.
 * release() frees the disc's texture when its effect is over (the mesh stays for the session, hidden).
 */
export function createSpiralDisc({ THREE, sizeDeg = 40, distanceM = 4, spinSec = 14, alphaMap = null, geometry = null,
  renderOrder = 9, name = 'xr-spiral', createCanvas = defaultCanvas, weaver = null, loadImage = null,
  motion = () => 'full' } = {}) {
  const ownGeo = !geometry;
  const geo = geometry || new THREE.PlaneGeometry(1, 1);
  const material = new THREE.MeshBasicMaterial({
    // no depth test: a bend in the tube must never cut the disc in half (the DOM spiral is an overlay too)
    transparent: true, depthWrite: false, depthTest: false, toneMapped: false, fog: false,
    blending: THREE.AdditiveBlending, alphaMap: alphaMap || null, opacity: 0,
  });
  const mesh = new THREE.Mesh(geo, material);
  mesh.name = name;
  mesh.renderOrder = renderOrder;
  mesh.frustumCulled = false;
  mesh.visible = false;
  const side = spanAt(sizeDeg, distanceM);
  mesh.scale.set(side, side, 1);
  mesh.position.set(0, 0, -distanceM);

  const state = { src: null, q: null, loop: 1000, mode: 'none', lastDraw: -1e9, spin: 0, gen: 0, ready: false };
  let canvas = null, ctx = null, texture = null;

  function ensureTexture() {
    if (texture) return;
    canvas = createCanvas(WEAVE_PX, WEAVE_PX);
    ctx = canvas.getContext('2d');
    texture = new THREE.CanvasTexture(canvas);
    if ('colorSpace' in texture && THREE.SRGBColorSpace) texture.colorSpace = THREE.SRGBColorSpace;
    material.map = texture;
    material.needsUpdate = true;
  }

  function drawWeave(now) {
    const phase = motion() === 'off' ? 0 : ((now % state.loop) + state.loop) % state.loop / state.loop;
    if (weaver && weaver.draw(ctx, state.q, phase, WEAVE_PX)) {
      texture.needsUpdate = true;
      state.ready = true;
      return true;
    }
    return false;
  }

  function useUrl(url) {
    state.mode = 'url';
    state.ready = false;
    const gen = ++state.gen;
    if (!url || !loadImage) return;
    loadImage(url, (img) => {
      if (gen !== state.gen || !img || !ctx) return;   // a newer pick, a failed load or a released disc
      try {
        const iw = img.naturalWidth || img.width || 1, ih = img.naturalHeight || img.height || 1;
        const s = Math.max(WEAVE_PX / iw, WEAVE_PX / ih);
        const sw = WEAVE_PX / s, sh = WEAVE_PX / s;
        ctx.clearRect(0, 0, WEAVE_PX, WEAVE_PX);
        ctx.drawImage(img, (iw - sw) / 2, (ih - sh) / 2, sw, sh, 0, 0, WEAVE_PX, WEAVE_PX);
        texture.needsUpdate = true;
        state.ready = true;
      } catch (e) { /* a picture that will not draw leaves the disc dark */ }
    });
  }

  const api = {
    mesh, material, state,
    get texture() { return texture; },
    /** A pick from loomSpirals (a { loom, params, href } wrapper or a url), or null. */
    setSource(src, now = 0) {
      state.src = src || null;
      if (!src) { state.mode = 'none'; state.ready = false; state.gen++; return; }
      ensureTexture();
      if (typeof src === 'object' && src.loom && src.params && weaver && weaver.supported()) {
        state.mode = 'weave';
        state.gen++;
        state.q = comfortParams(src.params);
        state.loop = Math.max(400, loopMs2(state.q));
        state.lastDraw = -1e9;
        if (!drawWeave(now)) useUrl(src.href || null);   // no WebGL: the wrapper's own gif floor
        return;
      }
      useUrl(typeof src === 'object' ? (src.href || null) : src);
    },
    setOpacity(v) {
      const o = v > 0 ? (v < 1 ? v : 1) : 0;
      material.opacity = o;
      mesh.visible = o > 0.002 && state.ready;
    },
    /** One frame: redraw a live weave (at most ~30 a second) or turn a picture. No allocation. */
    tick(now, dt) {
      if (!mesh.visible && !(material.opacity > 0.002 && state.mode !== 'none')) return;
      if (state.mode === 'weave') {
        if (now - state.lastDraw >= WEAVE_FRAME_MS && (motion() !== 'off' || state.lastDraw < 0)) {
          state.lastDraw = now;
          drawWeave(now);
        }
      } else if (state.mode === 'url' && motion() !== 'off' && spinSec > 0) {
        state.spin -= (dt * 2 * Math.PI) / spinSec;   // the CSS spins clockwise as seen
        mesh.rotation.z = state.spin;
      }
      mesh.visible = material.opacity > 0.002 && state.ready;
    },
    /** The effect is over: free the texture (the hidden mesh stays until dispose). */
    release() {
      state.gen++;
      state.src = null; state.mode = 'none'; state.ready = false;
      material.map = null;
      material.needsUpdate = true;
      if (texture) { try { texture.dispose(); } catch (e) { /* ignore */ } }
      texture = null; canvas = null; ctx = null;
      mesh.visible = false;
    },
    dispose() {
      api.release();
      if (mesh.parent) mesh.parent.remove(mesh);
      try { material.dispose(); } catch (e) { /* ignore */ }
      if (ownGeo) { try { geo.dispose(); } catch (e) { /* ignore */ } }
    },
  };
  return api;
}
