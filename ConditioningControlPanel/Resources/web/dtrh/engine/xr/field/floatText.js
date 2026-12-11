/* ============================================================================
 * engine/xr/field/floatText.js - the field's pop words in the world.
 *
 * chaosField.floatText() puts a short word where a bubble went (+N, SNAP,
 * LUCKY, PINK, DENIED, SHIELDED...) and the CSS rises it about 50 px while it
 * fades (cfFloat, 1.1 s). In the headset each word is drawn once into a small
 * pooled canvas through the kit's text drawing (engine/xr/ui/draw.js), at the
 * kit's texel density, and floated on the play shell the same way. Sizes keep
 * the CSS rem of each word class but never drop under the kit's legibility
 * floor (LEGIBILITY.minTextDeg, 1.1 degrees). One upload per word, none while
 * it floats; the pool reuses the oldest slot when it is full.
 *
 * Wave 6 (depth): a word is born a little nearer than the bubble it came from
 * (spawn's depthM, from the presenter) and drifts further toward the player as
 * it rises and fades; its size follows its distance so its angular size never
 * changes. The presenter's floor(az, el) keeps it out from behind the HUD and
 * order(dist) slots it into the field's back-to-front painter's order.
 * ==========================================================================*/

import { LEGIBILITY } from '../ui/theme.js';
import { drawText } from '../ui/draw.js';
import { degPerPx, pxToAngles, anglesToLocal, faceOrigin } from './shell.js';
import { DEPTH } from './volume.js';

const POOL = 10;
const CW = 512, CH = 128;
const LIFE_S = 1.1, RISE_PX = 52;

/** .cf-pop and its classes (styles.css): rem size, colour, glow. */
export const POP_STYLES = Object.freeze({
  '': { rem: 1.15, color: '#ffe9f4', glow: 'rgba(255, 105, 180, 0.9)' },
  'cf-pop--word': { rem: 1.15, color: '#ffe9f4', glow: 'rgba(255, 105, 180, 0.9)' },
  'cf-pop--gold': { rem: 1.15, color: '#ffd700', glow: 'rgba(255, 215, 0, 0.9)' },
  'cf-pop--snap': { rem: 1.15, color: '#8affaa', glow: 'rgba(90, 255, 150, 0.9)' },
  'cf-pop--bad': { rem: 1.35, color: '#ff5468', glow: 'rgba(255, 60, 90, 0.95)' },
  'cf-pop--freeze': { rem: 1.15, color: '#bfe9ff', glow: 'rgba(150, 210, 255, 0.95)' },
  'cf-pop--focus': { rem: 0.95, color: '#7ae0ff', glow: 'rgba(122, 224, 255, 0.8)' },
  'cf-pop--score': { rem: 0.9, color: '#ffe9a0', glow: 'rgba(255, 233, 160, 0.7)' },
  'cf-pop--biome': { rem: 1.05, color: '#9ce8a0', glow: 'rgba(156, 232, 160, 0.7)' },
  'cf-pop--biome-dim': { rem: 0.85, color: '#98a2aa', glow: null },
});
export function popStyle(cls) {
  const list = String(cls || '').split(/\s+/);
  for (let i = list.length - 1; i >= 0; i--) if (POP_STYLES[list[i]]) return POP_STYLES[list[i]];
  return POP_STYLES[''];
}

/** Degrees of view a word of this class takes on a field w x h (never under the legibility floor). */
export function popDeg(cls, w, h) {
  return Math.max(LEGIBILITY.minTextDeg, popStyle(cls).rem * 16 * degPerPx(w, h));
}

function defaultCanvas(w, h) {
  if (typeof document !== 'undefined' && document.createElement) {
    const c = document.createElement('canvas');
    c.width = w; c.height = h;
    return c;
  }
  if (typeof OffscreenCanvas !== 'undefined') return new OffscreenCanvas(w, h);
  throw new Error('xr field: no canvas available');
}

const WORD_RISE_M = DEPTH.wordRiseM;   // how much nearer a word comes over its life

export function createFloatText({ THREE, createCanvas = defaultCanvas, radius, renderOrder = 13,
  floor = null, order = null } = {}) {
  const group = new THREE.Group();
  group.name = 'xr-field-words';
  const geometry = new THREE.PlaneGeometry(1, 1);
  const slots = [];
  for (let i = 0; i < POOL; i++) {
    const canvas = createCanvas(CW, CH);
    const texture = new THREE.CanvasTexture(canvas);
    if ('colorSpace' in texture && THREE.SRGBColorSpace) texture.colorSpace = THREE.SRGBColorSpace;
    const material = new THREE.MeshBasicMaterial({ map: texture, transparent: true, depthTest: false, depthWrite: false, toneMapped: false, opacity: 0 });
    const mesh = new THREE.Mesh(geometry, material);
    mesh.renderOrder = renderOrder;
    mesh.frustumCulled = false;
    mesh.visible = false;
    group.add(mesh);
    slots.push({ canvas, ctx: canvas.getContext('2d'), texture, material, mesh, age: 0, live: false, x: 0, y: 0, born: 0, r0: radius, r: radius, k: 1 });
  }
  const _a = { az: 0, el: 0 };
  let seq = 0, uploads = 0;

  /** A word appears at field px (x, y), depthM metres out (default: the shell radius). view = { w, h }. */
  function spawn(text, x, y, cls, view, depthM = radius * 0.985, k = 1) {
    if (!text) return null;
    let slot = slots.find((q) => !q.live);
    if (!slot) slot = slots.reduce((a, b) => (a.born <= b.born ? a : b));
    const st = popStyle(cls);
    const deg = popDeg(cls, view.w, view.h);
    const px = Math.min(CH * 0.62, Math.round(deg * LEGIBILITY.texelsPerDeg));
    const ctx = slot.ctx;
    ctx.clearRect(0, 0, CW, CH);
    drawText(ctx, String(text), CW / 2, CH / 2, { px, weight: 800, color: st.color, align: 'center',
      glow: st.glow, glowBlur: st.glow ? px * 0.45 : 0, maxW: CW - 16, letterSpacing: 0.08 });
    slot.texture.needsUpdate = true; uploads++;
    slot.x = x; slot.y = y; slot.age = 0; slot.live = true; slot.born = ++seq;
    slot.r0 = Math.max(0.5, depthM);
    slot.k = k > 0 && k < 1 ? k : 1;   // over a far-plane bubble (wave 12) the word rises where that bubble is drawn
    slot.mesh.visible = true;
    slot.material.opacity = 0;
    place(slot, view, 1);
    return slot;
  }

  function place(slot, view, m) {
    const u = Math.min(1, slot.age / LIFE_S);
    const rise = m > 0 ? 6 - RISE_PX * u : 0;
    pxToAngles(slot.x, slot.y + rise, view.w, view.h, _a);
    if (slot.k !== 1) { _a.az *= slot.k; _a.el *= slot.k; }
    // nearer as it rises (eased out, 0.45 m a second at its start and slowing), never behind the HUD
    let r = slot.r0 - (m > 0 ? WORD_RISE_M * (1 - (1 - u) * (1 - u)) : 0);
    if (floor) r = Math.max(r, floor(_a.az, _a.el));
    slot.r = r;
    anglesToLocal(_a.az, _a.el, r, slot.mesh.position);
    faceOrigin(_a.az, _a.el, slot.mesh.rotation);
    // the quad: CW x CH canvas px at texelsPerDeg, in metres at its own distance (a constant angular size)
    const mPerDeg = r * Math.PI / 180;
    slot.mesh.scale.set((CW / LEGIBILITY.texelsPerDeg) * mPerDeg, (CH / LEGIBILITY.texelsPerDeg) * mPerDeg, 1);
    if (order) slot.mesh.renderOrder = order(r, slot.born);
  }

  /** Float and fade every live word (cfFloat: in by 12 %, out by 100 %). */
  function frame(dt, view, m = 1) {
    for (const slot of slots) {
      if (!slot.live) continue;
      slot.age += dt;
      const u = slot.age / LIFE_S;
      if (u >= 1) { slot.live = false; slot.mesh.visible = false; slot.material.opacity = 0; continue; }
      slot.material.opacity = u < 0.12 ? u / 0.12 : 1 - (u - 0.12) / 0.88;
      place(slot, view, m);
    }
  }

  function clear() { for (const s of slots) { s.live = false; s.mesh.visible = false; } }

  return {
    group, spawn, frame, clear,
    get live() { return slots.filter((s) => s.live).length; },
    get uploads() { return uploads; },
    dispose() {
      clear();
      for (const s of slots) { s.texture.dispose(); s.material.dispose(); group.remove(s.mesh); }
      geometry.dispose();
    },
  };
}
