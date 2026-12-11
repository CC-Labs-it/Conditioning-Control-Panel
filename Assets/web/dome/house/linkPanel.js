/* ============================================================================
 * dome/house/linkPanel.js - the code card in the headset (lane LINKDOOR,
 * 2026-12-10): the button "Link with the CCP app" over the doors opens it.
 *
 *   title   "Link this headset with the CCP app"
 *   line    "On your PC, open the VR page in the CCP app and type this code"
 *   code    the 8 symbols, big, in two groups (or the state in words: getting
 *           a code, too many codes, could not fetch, linked)
 *   time    how long the code still works; a new code comes by itself
 *   back    "Back to the doors", and Try again on a failure (the Y key opens the options as everywhere)
 * Drawn as the house draws its niche list (doors.js): one plate quad drawn once,
 * and what changes (the code, the time line) on small quads of their own
 * (ownquads.js), so the clock ticking once a second never redraws the card.
 * Hangs in the field group where the doors stand and at their size (twice the kit's legible size, so the code reads
 * from across the room); the flat page's mouse and the trigger press the same widgets; the menu shots know it by name.
 *
 * mountLinkPanel({ THREE, kit, xr, field, canvasFn, upload, on: { back(), retry() } })
 *   -> { show(on), get shown, frame(dt), set(view), panels(), widget(what), state(), dispose() }
 * view: house/link.js createLinkFlow().view().
 * ==========================================================================*/

import { LOOK, PLACE as DOOR_PLACE, wrapLines } from './doors.js';
import { createOwnQuads } from './ownquads.js';
import { LINK_COPY, leftLine } from './link.js';

export const LINK_PLACE = Object.freeze({ az: 0, el: 0, d: 1.45, scale: 2, name: 'house-link', fadeS: 0.3 });

const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : v);
const smooth = (u) => { const x = clamp01(u); return x * x * (3 - 2 * x); };

function roundRect(c, x, y, w, h, r) {
  c.beginPath();
  c.moveTo(x + r, y);
  c.lineTo(x + w - r, y);
  c.arcTo(x + w, y, x + w, y + r, r);
  c.lineTo(x + w, y + h - r);
  c.arcTo(x + w, y + h, x + w - r, y + h, r);
  c.lineTo(x + r, y + h);
  c.arcTo(x, y + h, x, y + h - r, r);
  c.lineTo(x, y + r);
  c.arcTo(x, y, x + r, y, r);
  c.closePath();
}

/** The words the code box shows for a phase (null: the code itself). */
export function stateWords(view) {
  const p = view && view.phase;
  if (p === 'showing' && view.code) return null;
  if (p === 'linked') return LINK_COPY.linked;
  if (p === 'limited') return LINK_COPY.limited;
  if (p === 'error') return LINK_COPY.error;
  return LINK_COPY.starting;
}

export function mountLinkPanel({ THREE, kit, xr, field, canvasFn = null, upload = null, on = {},
  renderOrder = DOOR_PLACE.renderOrder + 2 } = {}) {
  const { createPanel, button, paint, textPx, CSS_PX, drawText, fontOf } = kit;
  const mk = canvasFn || ((w, h) => { const c = document.createElement('canvas'); c.width = w; c.height = h; return c; });
  const call = (fn, ...a) => { if (typeof fn === 'function') { try { fn(...a); } catch (e) { /* a handler never breaks the card */ } } };
  const own = createOwnQuads({ THREE, createCanvas: mk, upload });
  const YH = Math.round(textPx('body') * 1.3);

  const NW = 1500, NP = 60;
  const titlePx = textPx('title'), linePx = textPx('body');
  // the line wrapped at the body size, so it reads at headset distance; one or two lines
  const measure = mk(4, 4).getContext('2d');
  measure.font = fontOf(linePx, 600);
  const lines = wrapLines(measure, LINK_COPY.line, NW - NP * 2).slice(0, 2);
  const lineH = Math.round(linePx * 1.3), lineTop = 170;
  const codeY = lineTop + lines.length * lineH + 30, codeH = 250, codeX = NP + 60, codeW = NW - (NP + 60) * 2;
  const timeY = codeY + codeH + 22, timeH = Math.round(textPx('small') * 1.5);
  const rowY = timeY + timeH + 36;
  const NH = rowY + YH + 50;

  const panel = createPanel({ THREE, createCanvas: mk, width: NW, height: NH, background: null, name: LINK_PLACE.name, renderOrder });
  panel.add(paint({ x: 0, y: 0, w: NW, h: NH, key: 'link-plate', draw: (c) => {
    c.save();
    roundRect(c, 6, 6, NW - 12, NH - 12, 38);
    c.shadowColor = LOOK.edgeGlow; c.shadowBlur = 40;
    c.fillStyle = LOOK.panelFill; c.fill();
    c.shadowBlur = 0; c.lineWidth = 2 * CSS_PX; c.strokeStyle = LOOK.edge; c.stroke();
    c.restore();
    drawText(c, LINK_COPY.title, NW / 2, 86, { px: titlePx, weight: 800, color: LOOK.ink, align: 'center', glow: 'rgba(255, 111, 181, 0.6)', glowBlur: 24, maxW: NW - NP * 2 });
    lines.forEach((t, i) => drawText(c, t, NW / 2, lineTop + i * lineH + lineH / 2, { px: linePx, weight: 600, color: LOOK.lede, align: 'center', maxW: NW - NP * 2 }));
  } })).hit = () => null;

  let view = { phase: 'idle', code: null, groups: null, leftMs: 0, open: false };
  let timeText = '';
  // the code box: the two groups, big, or the state in words
  const codeItem = own.add(panel, { x: codeX, y: codeY, w: codeW, h: codeH, pad: 30, art: (c) => {
    c.save();
    roundRect(c, codeX, codeY, codeW, codeH, 34);
    c.fillStyle = 'rgba(10, 6, 20, 0.85)'; c.fill();
    c.lineWidth = 1.5 * CSS_PX; c.strokeStyle = view.phase === 'linked' ? LOOK.violet : 'rgba(226, 88, 158, 0.7)'; c.stroke();
    c.restore();
    const words = stateWords(view);
    const cy = codeY + codeH / 2;
    if (!words) {
      // the code is never cut: both groups measured with their spacing, the size lowered until the wider one fits
      const [a, b] = view.groups || ['', ''];
      const half = codeW / 2 - 60;
      let px = 176;
      c.save();
      c.font = fontOf(px, 800);
      if ('letterSpacing' in c) c.letterSpacing = Math.round(0.12 * px) + 'px';
      const wide = Math.max(c.measureText(a).width, c.measureText(b).width);
      c.restore();
      if (wide > half) px = Math.floor(px * half / wide);
      drawText(c, a, NW / 2 - 40, cy, { px, weight: 800, color: LOOK.ink, align: 'right', letterSpacing: 0.12, glow: LOOK.pink, glowBlur: 30 });
      drawText(c, b, NW / 2 + 40, cy, { px, weight: 800, color: LOOK.ink, align: 'left', letterSpacing: 0.12, glow: LOOK.pink, glowBlur: 30 });
      return;
    }
    const big = view.phase === 'linked';
    const px = big ? Math.round(textPx('title') * 1.2) : linePx;
    c.save(); c.font = fontOf(px, big ? 800 : 600); const ws = wrapLines(c, words, codeW - 120).slice(0, 3); c.restore();
    const h = Math.round(px * 1.3);
    ws.forEach((t, i) => drawText(c, t, NW / 2, cy - ((ws.length - 1) * h) / 2 + i * h, { px, weight: big ? 800 : 600,
      color: big ? LOOK.ink : LOOK.line, align: 'center', glow: big ? LOOK.violetGlow : null, glowBlur: big ? 30 : 0, maxW: codeW - 80 }));
  } });
  const timeItem = own.add(panel, { x: NP, y: timeY, w: NW - NP * 2, h: timeH, pad: 10, art: (c) => {
    if (timeText) drawText(c, timeText, NW / 2, timeY + timeH / 2, { px: textPx('small'), weight: 500, color: LOOK.mute, align: 'center', maxW: NW - NP * 2 });
  } });

  const backW = Math.round(textPx('small') * 11), retryW = Math.round(textPx('small') * 7);
  const backBtn = panel.add(button({ x: NP, y: rowY, w: backW, h: YH, size: 'small', label: LINK_COPY.back, onPress: () => call(on.back) }));
  own.widget(panel, backBtn, 16);
  const retryBtn = panel.add(button({ x: NW - NP - retryW, y: rowY, w: retryW, h: YH, size: 'small', label: LINK_COPY.retry, primary: true, visible: false, onPress: () => call(on.retry) }));
  own.widget(panel, retryBtn, 16);

  panel.placeAt({ az: LINK_PLACE.az, el: LINK_PLACE.el, distanceM: LINK_PLACE.d });
  { const sc = panel.mesh.scale, k = LINK_PLACE.scale || 1; sc.set(sc.x * k, sc.y * k, sc.z * k); }
  const root = new THREE.Group();
  root.name = 'house-link-root';
  field.add(root);
  panel.setOpacity(0);
  root.add(panel.mesh);
  panel.bindRays(xr);
  own.screen(panel);
  const fade = { want: false, a: 0 };

  function set(v) {
    if (!v) return;
    const was = view;
    view = { ...v };
    const t = view.phase === 'showing' && view.code ? leftLine(view.leftMs) : '';
    if (t !== timeText) { timeText = t; own.stale(timeItem); }
    if (was.phase !== view.phase || was.code !== view.code) own.stale(codeItem);
    retryBtn.set({ visible: view.phase === 'error' });
  }

  return {
    show(on2) { fade.want = !!on2; },
    get shown() { return fade.want; },
    set,
    frame(dt) {
      const s = Math.max(0, Math.min(0.1, Number(dt) || 0));
      const to = fade.want ? 1 : 0;
      if (fade.a !== to) { fade.a = clamp01(fade.a + (to ? 1 : -1) * s / LINK_PLACE.fadeS); panel.setOpacity(smooth(fade.a)); }
      own.frame(typeof performance !== 'undefined' ? performance.now() : 0, () => fade.want || panel.mesh.visible);
    },
    panels: () => (fade.want ? [panel] : []),
    /** Probes: back, retry, code -> [panel, widget]. */
    widget(what) {
      const w = what === 'back' ? backBtn : what === 'retry' ? retryBtn : what === 'code' ? { x: codeX, y: codeY, w: codeW, h: codeH } : null;
      return w ? [panel, w] : null;
    },
    state: () => ({ shown: fade.want, alpha: +fade.a.toFixed(2), phase: view.phase, code: !!view.code, time: timeText ? 'shown' : '', retry: !!retryBtn.visible, own: own.stats() }),
    dispose() { own.dispose(); panel.dispose(); if (root.parent) root.parent.remove(root); },
  };
}
