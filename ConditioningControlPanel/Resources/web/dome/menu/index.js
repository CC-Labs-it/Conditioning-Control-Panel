/* ============================================================================
 * dome/menu/index.js - the audio menu in the headset (lane C point 7, family
 * `menu`).
 *
 * One canvas-texture panel from the DtRH headset UI kit (dtrh/engine/xr/ui,
 * imported where it sits), in the look of the DtRH option picker
 * (engine/xr/hands/picker.js): the dark card, the pink ring on the picked row,
 * the kit's legible text steps. One quad, so one draw call and two triangles
 * per eye, redrawn only when something it shows changes (at most 30 times a
 * second while an ease runs).
 *
 * It opens about 1.1 m out on the side of the hand that pressed 'a', a little
 * under eye height, facing the head, and stays where it opened (in the rig, not
 * in the world group, so the dome's tilt never turns it). Opening and closing
 * fade over 300 ms with a small grow; the picked row's ring slides to its row
 * over 300 ms; a changed value fades in over 300 ms. The state machine is
 * dome/menu/state.js; what the rows change lives in the sound module and is
 * reached through dome/sound/controls.js. Wave 3 adds Clip volume, a row whose
 * right half is a bar (the kit's bar widget, inside the same canvas, so still
 * one draw call) with the level read out beside the label.
 *
 * Wave 5: a Niche row on top (dome/presets: left and right walk the presets,
 * the trigger opens the niche card), and every colour the panel draws comes
 * from the preset's palette by role (menuLook below): the card, its ring, the
 * picked row, the rows' hover, the buttons, the text and the bar. The rows are
 * the kit's buttons (whose colours are props) under one painted text layer, in
 * place of the kit's list, whose hover ring is a fixed pink. On 'preset' the
 * colours ease over LOOK_EASE_S.
 *
 * Wave 6: a Motion row after Tilt (full | low, core/motion.js; the panel grows
 * by one row), and in low motion the panel's small grow as it opens is half as
 * big (0.97 to 1 in place of 0.94 to 1); the fade and the ring's slide stay.
 * ==========================================================================*/

import * as kit from '../../dtrh/engine/xr/ui/index.js';
import { familyOff } from '../../dtrh/engine/xr/switches.js';
import { createMenuState, ROWS } from './state.js';
import { getControls } from '../sound/controls.js';
import { getPresets } from '../presets/index.js';
import { paletteFor, rgba, mixHex, PALETTE_ROLES } from '../core/palette.js';
import { motionK } from '../core/motion.js';
import { getOnboard } from '../onboard/index.js';

export const LOOK_EASE_S = 1;
/** Wave 12: the dome is called the Hypnodrome; its menu's header says so (it said 'sound'). */
export const MENU_TITLE = 'Hypnodrome';

/**
 * The panel's colours from a palette (roles of core/palette.js). For trance they sit within a few steps of the
 * kit's own (cardBg rgba(9, 4, 15), btnHoverBg rgba(50, 22, 62), pink #ff69b4, hudText #ffdef0). Pure.
 */
export function menuLook(p) {
  const pal = p || paletteFor();
  return {
    bg: rgba(mixHex(pal.ink, '#000000', 0.45), 0.95),
    ring: rgba(pal.accent, 0.65),
    title: pal.pale,
    text: pal.pale,
    dim: rgba(pal.pale, 0.75),
    pickFill: rgba(mixHex(pal.ink, pal.accent, 0.16), 0.95),
    pickRing: pal.accent,
    rowBg: 'rgba(255, 255, 255, 0.04)',
    rowRing: 'rgba(0, 0, 0, 0)',
    btnBg: rgba(mixHex(pal.ink, pal.second, 0.12), 0.9),
    btnRing: rgba(pal.accent, 0.55),
    btnText: '#ffffff',
    hint: rgba(pal.pale, 0.92),
    bar: pal.accent,
  };
}

/** A palette t of the way from a to b, role by role. */
export function mixPalette(a, b, t) {
  const out = {};
  for (const r of PALETTE_ROLES) out[r] = mixHex(a[r], b[r], t);
  return out;
}

export const FAMILY = 'menu';
export const MENU = Object.freeze({
  distanceM: 1.1,      // the brief's "about 1.1 m in front of that hand's side"
  sideDeg: 24,         // how far toward the hand's side it opens
  dropDeg: 12,         // a little under eye height
  fadeS: 0.3,
  slideS: 0.3,
  growFrom: 0.94,
  maxHz: 30,
});
/** Wave 6: the scale the panel grows from as it opens, for a motion share k (1 full: 0.94; 0.5 low: 0.97). */
export const openGrowFrom = (k = 1) => 1 - (1 - MENU.growFrom) * (k > 0 ? (k < 1 ? k : 1) : 0);
const W_PX = 1150;
const PAD = 40;

const easeInOut = (u) => { const x = u < 0 ? 0 : u > 1 ? 1 : u; return x * x * (3 - 2 * x); };

/** Build the panel and its widgets. Exported for the node test (fake THREE, stub canvas). */
export function buildMenuPanel({ THREE, createCanvas, onRow, onButton, look: lookIn = null } = {}) {
  const { textPx, CSS_PX } = kit;
  const look = { ...(lookIn || menuLook()) };   // read by the painted layers at draw time; setLook() swaps it
  const rowH = Math.round(textPx('body') * 1.45 + textPx('small') * 1.1);
  const gap = 10;
  const titleH = Math.round(textPx('title') * 1.4);
  const btnH = Math.round(textPx('body') * 1.6);
  const hintH = Math.round(textPx('small') * 1.5);
  const listH = ROWS.length * (rowH + gap);
  const H = PAD + titleH + listH + gap + btnH + gap + hintH + PAD;
  const panel = kit.createPanel({ THREE, width: W_PX, height: H, name: 'dome-menu', background: null, overlay: true,
    renderOrder: 40, maxHz: MENU.maxHz, ...(createCanvas ? { createCanvas } : {}) });
  // the card itself, in the palette (the kit's 'card' background is a fixed pink ring)
  panel.add(kit.paint({ x: 0, y: 0, w: W_PX, h: H, key: 'menu-bg',
    draw(ctx) { kit.plate(ctx, 0, 0, W_PX, H, { radius: kit.RADII.card * CSS_PX, fill: look.bg, ring: look.ring }); } }));
  const listY = PAD + titleH;
  const listW = W_PX - PAD * 2;
  const slide = { y: listY, from: listY, to: listY, t: 1 };
  // the picked row's ring, drawn under the rows so their text sits on it; it slides between rows
  const ring = panel.add(kit.paint({ x: PAD, y: listY, w: listW, h: listH, key: 0,
    draw(ctx, w) { kit.plate(ctx, w.x, slide.y, w.w, rowH, { radius: 12 * CSS_PX, fill: look.pickFill, ring: look.pickRing }); } }));
  const title = panel.add(kit.text({ x: PAD, y: PAD, w: listW, h: titleH, text: MENU_TITLE, size: 'title', color: look.title, align: 'center' }));
  // the rows: one kit button each (it takes the ray and tints on hover in the palette), the words painted over all
  const rowButtons = ROWS.map((r, i) => panel.add(kit.button({ x: PAD, y: listY + i * (rowH + gap), w: listW, h: rowH, label: '',
    radius: kit.RADII.card, bg: look.rowBg, ring: look.rowRing, hoverBg: look.pickFill, hoverRing: look.pickRing,
    onPress: () => { if (onRow) onRow(i); } })));
  const rowItems = { items: [] };
  const words = panel.add(kit.paint({ x: PAD, y: listY, w: listW, h: listH, key: '',
    draw(ctx) {
      const pad = 10 * CSS_PX;
      rowItems.items.forEach((it, i) => {
        const y = listY + i * (rowH + gap);
        const alpha = it.alpha == null ? 1 : it.alpha;
        if (alpha <= 0) return;
        const color = it.color || look.text;
        kit.drawText(ctx, it.text, PAD + pad, y + rowH * 0.36, { px: textPx('body'), color, alpha, maxW: listW - pad * 2 });
        if (it.sub) kit.drawText(ctx, it.sub, PAD + pad, y + rowH * 0.74, { px: textPx('small'), weight: 600, color, alpha: alpha * 0.8, maxW: listW - pad * 2 });
      });
    } }));
  words.hit = () => null;   // the words never take the ray: the press reaches the row's button under them
  const list = {
    get props() { return rowItems; },
    set(patch) { if (patch && patch.items) { rowItems.items = patch.items; words.set({ key: JSON.stringify(patch.items) }); } },
  };
  const by = listY + listH + gap;
  const bw = Math.round((W_PX - PAD * 2 - gap * 2) / 4);
  const btnColours = () => ({ bg: look.btnBg, ring: look.btnRing, hoverBg: look.pickFill, hoverRing: look.pickRing, color: look.btnText });
  const back = panel.add(kit.button({ x: PAD, y: by, w: bw, h: btnH, label: '‹', size: 'title', ...btnColours(), onPress: () => onButton && onButton('back') }));
  const onOff = panel.add(kit.button({ x: PAD + bw + gap, y: by, w: W_PX - PAD * 2 - (bw + gap) * 2, h: btnH, label: PANEL_WORDS.button, ...btnColours(), onPress: () => onButton && onButton('toggle') }));
  const next = panel.add(kit.button({ x: W_PX - PAD - bw, y: by, w: bw, h: btnH, label: '›', size: 'title', ...btnColours(), onPress: () => onButton && onButton('next') }));
  const hint = panel.add(kit.text({ x: PAD, y: H - PAD - hintH, w: W_PX - PAD * 2, h: hintH, size: 'small', align: 'center',
    text: PANEL_WORDS.hint, color: look.hint }));
  // wave 3: the Clip volume row carries a bar on its right half, drawn over the list, its value read out as "35 %"
  const sliderRow = ROWS.findIndex((r) => r.id === 'clipvol');
  let slider = null, sliderText = null;
  if (sliderRow >= 0) {
    const rowW = W_PX - PAD * 2;
    const rowY = listY + sliderRow * (rowH + gap);
    const barH = Math.round(textPx('small') * 0.8);
    const barX = PAD + Math.round(rowW * 0.48);
    const textW = Math.round(textPx('body') * 3.4);
    const end = PAD + rowW - 14 * CSS_PX;
    slider = panel.add(kit.bar({ x: barX, y: Math.round(rowY + (rowH - barH) / 2), w: end - textW - 10 * CSS_PX - barX, h: barH,
      value: 0, alpha: 0, fill: look.bar }));
    sliderText = panel.add(kit.text({ x: end - textW, y: rowY, w: textW, h: rowH, text: '', size: 'body', align: 'right', alpha: 0, color: look.text }));
    slider.hit = () => null; sliderText.hit = () => null;   // the row's button under them takes the press
  }
  /** Swap every colour for a new look (menuLook of the palette now); the panel redraws once. */
  function setLook(nextLook) {
    Object.assign(look, nextLook);
    for (const b of rowButtons) b.set({ bg: look.rowBg, ring: look.rowRing, hoverBg: look.pickFill, hoverRing: look.pickRing });
    for (const b of [back, onOff, next]) b.set(btnColours());
    title.set({ color: look.title });
    hint.set({ color: look.hint });
    if (slider) { slider.set({ fill: look.bar }); sliderText.set({ color: look.text }); }
    panel.invalidate();
  }
  return { panel, list, ring, slide, rowH, gap, listY, back, onOff, next, hint, slider, sliderText, sliderRow, height: H, look, setLook, rowButtons };
}

/** Wave 10: what the middle button and the bottom line say for the picked row. On Leave the button leaves, so it never reads "on / off" there. */
export const PANEL_WORDS = Object.freeze({
  button: 'on / off',
  hint: 'stick picks and changes  ·  trigger on / off  ·  A closes',
  leaveButton: 'leave',
  leaveHint: 'stick picks  ·  trigger leaves  ·  A closes',
});
export function panelWordsFor(id) {
  return id === 'leave'
    ? { button: PANEL_WORDS.leaveButton, hint: PANEL_WORDS.leaveHint }
    : { button: PANEL_WORDS.button, hint: PANEL_WORDS.hint };
}

/** The bar's value and strength for a view: the clip level, full when Clip sound is on, faint when off, hidden when not here. */
export function sliderFor(view) {
  const r = view.find((v) => v.slider);
  if (!r || !r.has) return { value: 0, alpha: 0, text: '' };
  return { value: Math.max(0, Math.min(1, Number(r.level) || 0)), alpha: r.on ? 1 : 0.45, text: String(r.value) };
}

/** The list items for a view (dome/menu/state.js view()), with the changed row's value fading in by `fresh` 0..1. */
export function itemsFor(view, freshRow = -1, fresh = 1, dimColour = menuLook().dim) {
  return view.map((r, i) => {
    const state = r.layer && r.has ? (r.on ? 'on' : 'off') : '';
    const v = r.has ? r.value : 'not here';
    // wave 9: a plain row (How it works) has nothing to step through, so no arrows
    const sub = r.selected && r.has && !r.plain ? `‹  ${v}  ›${state ? '     ' + state : ''}` : `${v}${state ? '     ' + state : ''}`;
    const dim = (r.layer || r.slider) && !r.on;
    return {
      key: r.id, text: r.label, sub,
      alpha: (r.selected ? 1 : 0.8) * (dim ? 0.7 : 1) * (i === freshRow ? 0.35 + 0.65 * fresh : 1),
      color: dim ? dimColour : undefined,
    };
  });
}

export async function mount({ THREE, xr, dome } = {}) {
  if (!THREE || !xr || !dome || familyOff(FAMILY)) return { dispose() {}, off: true };
  // wave 9: the first open on a device lands on Tilt; the How it works row asks dome/onboard for the welcome card
  const state = createMenuState({ dome, controls: () => getControls(dome), presets: () => getPresets(dome), onboard: () => getOnboard(dome),
    firstOpen: { storage: typeof localStorage !== 'undefined' ? localStorage : null } });
  // wave 5: the palette in force, eased over LOOK_EASE_S on every 'preset'
  const pal = { from: (dome.preset && dome.preset.palette) || paletteFor(), to: (dome.preset && dome.preset.palette) || paletteFor(), t: 1 };
  const palNow = () => (pal.t >= 1 ? pal.to : mixPalette(pal.from, pal.to, pal.t * pal.t * (3 - 2 * pal.t)));
  let lookNow = menuLook(palNow());
  const root = new THREE.Group();
  root.name = 'dome-menu-root';
  let built = null;
  let alpha = 0;
  let drawnVersion = -1;
  let drawnWords = PANEL_WORDS.button;   // what the middle button reads now; a fresh panel starts on "on / off"
  let fresh = 1, freshRow = -1, seenChangeAt = 0;
  let removeRay = null;
  const offs = [];

  function ensure() {
    if (built) return built;
    drawnWords = PANEL_WORDS.button;
    built = buildMenuPanel({ THREE, look: lookNow,
      onRow: (i) => state.trigger(i),
      onButton: (what) => { if (what === 'back') state.change(-1); else if (what === 'next') state.change(1); else state.toggle(); },
    });
    built.panel.setOpacity(0);
    root.add(built.panel.mesh);
    return built;
  }

  /** Where it opens: the head's position and facing now (rig space), turned toward the hand's side. */
  function placeFor(hand) {
    const h = xr.head;
    const f = new THREE.Vector3(0, 0, -1).applyQuaternion(h.quaternion);
    let yaw = Math.atan2(-f.x, -f.z);
    if (!isFinite(yaw)) yaw = 0;
    root.position.copy(h.position);
    root.rotation.set(0, yaw, 0);
    const side = hand === 'left' ? -1 : 1;
    built.panel.placeAt({ az: side * MENU.sideDeg, el: -MENU.dropDeg, distanceM: MENU.distanceM });
    built.baseScale = built.panel.mesh.scale.x;
  }

  function refresh() {
    if (!built) return;
    const view = state.view();
    built.list.set({ items: itemsFor(view, freshRow, fresh, lookNow.dim) });
    const words = panelWordsFor(ROWS[state.row] && ROWS[state.row].id);
    if (words.button !== drawnWords) { built.onOff.set({ label: words.button }); built.hint.set({ text: words.hint }); drawnWords = words.button; }
    if (built.slider) {
      const s = sliderFor(view);
      built.slider.set({ value: s.value, alpha: s.alpha });
      built.sliderText.set({ text: s.text, alpha: s.alpha });
    }
    const to = built.listY + state.row * (built.rowH + built.gap);
    if (to !== built.slide.to) { built.slide.from = built.slide.y; built.slide.to = to; built.slide.t = 0; }
    drawnVersion = state.version;
  }

  function onOpenChange() {
    if (state.open) {
      ensure();
      if (!root.parent) (xr.rig || xr.rigLocked).add(root);
      placeFor(state.hand);
      built.slide.y = built.slide.to = built.slide.from = built.listY + state.row * (built.rowH + built.gap);
      built.slide.t = 1;
      refresh();
      built.panel.setVisible(true);
      if (!removeRay) removeRay = built.panel.bindRays(xr);
    } else if (built) {
      built.panel.unbindRays();
      removeRay = null;
    }
  }

  let wasOpen = false;
  offs.push(dome.on('button', (e) => { state.onButton(e); if (state.open !== wasOpen) { wasOpen = state.open; onOpenChange(); } }));
  offs.push(dome.on('stick', (e) => { state.onStick(e); }));
  offs.push(dome.on('surface', () => { state.close(); }));
  offs.push(dome.on('preset', (p, meta) => {
    if (!p || !p.palette) return;
    pal.from = palNow(); pal.to = p.palette; pal.t = meta && meta.first ? 1 : 0;
    if (pal.t >= 1) { lookNow = menuLook(pal.to); if (built) { built.setLook(lookNow); refresh(); } }
  }));

  offs.push(xr.on('frame', (dt) => {
    state.tick(dt);
    if (state.open !== wasOpen) { wasOpen = state.open; onOpenChange(); }
    if (pal.t < 1) {
      pal.t = Math.min(1, pal.t + Math.max(0, Number(dt) || 0) / LOOK_EASE_S);
      lookNow = menuLook(palNow());
      if (built) { built.setLook(lookNow); if (state.open) refresh(); }
    }
    if (!built) return;
    const s = Math.max(0, Number(dt) || 0);
    const want = state.open ? 1 : 0;
    if (alpha !== want) {
      alpha = want > alpha ? Math.min(1, alpha + s / MENU.fadeS) : Math.max(0, alpha - s / MENU.fadeS);
      built.panel.setOpacity(alpha);
      // wave 6: in low motion the small grow is half as big (core/motion.js); the fade is the same
      const from = openGrowFrom(motionK());
      const g = (from + (1 - from) * easeInOut(alpha)) * (built.baseScale || 1);
      built.panel.mesh.scale.set(g, g, g);
      if (alpha === 0) { built.panel.setVisible(false); if (root.parent) root.parent.remove(root); }
    }
    // a value that just changed fades in; the ring slides to its row
    const lc = state.lastChange;
    if (lc.at !== seenChangeAt) { seenChangeAt = lc.at; freshRow = lc.row; fresh = 0; }
    let moving = false;
    if (fresh < 1) { fresh = Math.min(1, fresh + s / MENU.fadeS); moving = true; }
    const sl = built.slide;
    if (sl.t < 1) {
      sl.t = Math.min(1, sl.t + s / MENU.slideS);
      sl.y = sl.from + (sl.to - sl.from) * easeInOut(sl.t);
      built.ring.set({ key: Math.round(sl.y) });
      moving = true;
    }
    if (state.open && (moving || state.version !== drawnVersion || dirtyView())) refresh();
    if (alpha > 0) built.panel.update(typeof performance !== 'undefined' ? performance.now() : 0);
  }));

  // the sound module's values move on their own (a track ends, a voice is missing): look once a second
  let lastLook = 0, lastKey = '';
  function dirtyView() {
    const now = state.clock;
    if (now - lastLook < 1) return false;
    lastLook = now;
    const key = JSON.stringify(state.view().map((r) => [r.value, r.on]));
    if (key === lastKey) return false;
    lastKey = key;
    return true;
  }

  const offEnd = xr.on('end', () => { state.close(); wasOpen = false; onOpenChange(); alpha = 0; if (built) { built.panel.setOpacity(0); built.panel.setVisible(false); } if (root.parent) root.parent.remove(root); });
  offs.push(offEnd);

  const api = {
    state,
    get panel() { return built ? built.panel : null; },
    get alpha() { return alpha; },
    root,
    dispose() {
      for (const off of offs) { try { off(); } catch (e) { /* ignore */ } }
      offs.length = 0;
      if (state.open) state.close();
      if (built) { built.panel.dispose(); built = null; }
      if (root.parent) root.parent.remove(root);
    },
  };
  if (typeof window !== 'undefined') window.__domeMenu = api;
  return api;
}
