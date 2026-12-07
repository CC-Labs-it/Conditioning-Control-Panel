/* ============================================================================
 * xrWarren.js - the Warren's front door in the headset (VR wave 5).
 *
 * In an immersive WebXR session only the WebGL canvas reaches the headset, so
 * the Warren's DOM chrome (game/warren.js) is invisible there and a descent
 * could only be started from the flat page. This module draws that chrome on
 * canvas-texture panels (engine/xr/ui, with the Warren helpers in
 * engine/xr/warren) in xr.rigLocked, fed by ONE source: the observer seam on
 * the live Warren (warren.observe / warren.snapshot / onWarren).
 *
 * Drawn: the marquee logo and its line, the rank and wallet chips (a spend
 * dips the chip like the DOM's drain), the FALL IN setup (the caption and the
 * drop-in hint, difficulty segments with the locked one marked, length chips
 * and the endless toggle, the Hourglass as minus and plus buttons in the
 * slider's own 30 s steps, the dice and the saved presets to load), the dock's
 * how to play and wake up, the hint line, the unlock cards (4.5 s each on the
 * session frame clock), the first-run intro with its "i understand. take me
 * down" gate, and the how-to-play cards with back, next and done.
 *
 * Not drawn, on purpose: typing a length and naming or deleting a preset need a
 * keyboard (they stay on the flat page); the DOM options panel is its own DOM
 * sheet (the dock's options row opens the headset's own option picker
 * instead); fullscreen means nothing in a headset; report bug opens a desktop
 * form. The station sheets, the worktable and the Loom are a later wave: while
 * one is open a quiet line under the setup says so.
 *
 * Wave 10 (lane M), the main menu: the dock gains the menu's own rows on top,
 * "niche · <name>" (reopens the niche card), "skip the tutorial" while the
 * tutorial is still ahead of the save (the browser host's skip-tutorial op,
 * through engine/xr/ui/hostMenu.js) and "options" (the option picker a
 * thumbstick press opens, now also by ray). While no niche was ever chosen the
 * niche card (engine/xr/ui/nicheCard.js) is the first thing the menu shows:
 * every pack of webhost/packs.js with its blurb, one press to choose.
 *
 * Every control calls the DOM control's own handler (the seam hands over the
 * element's click), so the Warren's rules, sounds and meta-commands are the
 * very ones a mouse click runs. Wake up ends the XR session through
 * session.js's own Enter / Exit VR button and then runs the DOM button.
 *
 * Trance rules: panels ease in and out over 300 ms, nothing scales, shakes or
 * flashes; all timing runs on the session's frame clock (xr 'frame').
 *
 * Attach: autoInstall() (loaded by warren.js only on the web page with the
 * browser host stand-in) follows the live Warren at once, mounts on xr
 * 'start', draws on 'frame' and unmounts on 'end', disposing every texture.
 * Inside the desktop app this file is never imported.
 * ==========================================================================*/

import { onWarren } from './warren.js';
import * as WR from '../engine/xr/warren/index.js';
import { createNicheCard } from '../engine/xr/ui/nicheCard.js';
import { headsetWords } from '../engine/xr/ui/words.js';

const { WARREN_LAYOUT: LAYOUT, WARREN_SIZE: SIZE, WARREN_TIMING: TIMING, WARREN_LOOK: LOOK, MONO, rgbaOf } = WR;
export { LAYOUT as WARREN_LAYOUT, TIMING as WARREN_TIMING };

const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : v);
const smooth = (u) => { const x = clamp01(u); return x * x * (3 - 2 * x); };

/**
 * The hint line as the headset shows it: the keyboard's hold-ESC clause is left off (the dock has wake up), and
 * once the tutorial is skipped (tutorial: false) the first-descent promise that she will show the verbs goes too.
 */
export function headsetHint(s, { tutorial = true } = {}) {
  let out = String(s == null ? '' : s).replace(/\s*·\s*hold ESC to wake up/i, '');
  if (!tutorial) out = out.replace(/^your first descent is a gentle one\.\s*she.ll show you the verbs\.\s*/i, '');
  return headsetWords(out);   // wave 12: a mouse gesture in the hint reads as the headset's
}

/** Wave 10 (lane M): the menu rows the headset adds to the Warren's dock, and their copy. */
export const MENU_COPY = Object.freeze({
  niche: (name) => `niche · ${name}`,
  skip: 'skip the tutorial',
  options: '⚙ options',
});
/**
 * Wave 10 (lane M): where the dock and the niche card sit. The dock's top edge is pinned level with the setup
 * sheet's, just left of it, so its rows grow down as the menu adds them; the niche card stands where the modals do.
 */
export const MENU_LAYOUT = Object.freeze({
  dock: { az: -29, topEl: -13, distanceM: 1.5 },
  niche: { az: 0, topEl: 20, distanceM: 1.4 },
});
const DOCK_W = 720;          // canvas px: "skip the tutorial" at the small step, with the pill's padding
const DOCK_MAX_ROWS = 6;     // niche, skip, options, how to play, wake up, and room for one more

/** The note under the setup while a station's DOM panes are open (they reach the headset in a later wave). */
export const STATION_NOTE = 'its shelves are not in the headset yet · aim at its card again to close it';

/** Opacity of an element `age` ms into a `life` ms span with fade in / fade out spans. */
export function lifeAlpha(age, life, inMs, outMs) {
  if (age < 0 || age >= life) return 0;
  if (age < inMs) return clamp01(age / Math.max(1, inMs));
  if (age > life - outMs) return clamp01((life - age) / Math.max(1, outMs));
  return 1;
}

/** hubDrain as an opacity dip: down to `dip` at 28 % of the span, back up by its end. */
export function drainAlpha(age, span = TIMING.drainMs, dip = TIMING.drainDip) {
  if (!(age >= 0) || age >= span) return 1;
  const u = age / span;
  const k = u < 0.28 ? smooth(u / 0.28) : smooth(1 - (u - 0.28) / 0.72);
  return 1 - (1 - dip) * k;
}

function defaultCanvas(w, h) {
  if (typeof document !== 'undefined' && document.createElement) {
    const c = document.createElement('canvas');
    c.width = w; c.height = h;
    return c;
  }
  if (typeof OffscreenCanvas !== 'undefined') return new OffscreenCanvas(w, h);
  throw new Error('xr warren: no canvas available');
}

function defaultEndSession() {
  // session.js's own Enter / Exit VR button: its click ends the live session (renderer.xr.getSession().end())
  const b = typeof document !== 'undefined' && document.getElementById ? document.getElementById('enter-vr') : null;
  if (!b) throw new Error('xr warren: no Exit VR button');
  b.click();
}

/**
 * createXrWarren({ THREE, kit, xr, source?, images?, createCanvas?, endSession?, setTimer?, clearTimer?,
 *   packs?, menu?, openOptions? })
 * kit = the engine/xr/ui exports. Returns { mount(), unmount(), tick(dt), handle(type, data), setSource(w),
 * openNiche(), panels, state, niche, mounted }.
 *
 * Wave 10 (lane M), each optional so the presenter still runs without them:
 *   packs        webhost/packs.js (PACKS, chosenPackId, currentPack, choosePack, onPack): the niche card, asked
 *                for first when no niche was ever chosen, and the dock row "niche · <name>" that reopens it
 *   menu         { tutorialOpen(), skipTutorial(), onChange(fn) } (engine/xr/ui/hostMenu.js through the browser
 *                host): the dock row "skip the tutorial" while the tutorial is ahead
 *   openOptions  () => void: the dock's options row opens the headset's own option picker
 */
export function createXrWarren({ THREE, kit, xr = null, source = null, images = WR.createImageCache(),
  createCanvas = defaultCanvas, endSession = defaultEndSession,
  setTimer = (f, ms) => setTimeout(f, ms), clearTimer = (id) => clearTimeout(id),
  packs = null, menu = null, openOptions = null } = {}) {
  const { createPanel, text, icon, button, paint, textPx, degOfPx, CSS_PX, COLORS, RADII, plate, drawCover, drawContain } = kit;
  const T = (step) => textPx(step);
  const px = (css) => Math.round(css * CSS_PX);
  const PARA_DEG = 1.2;             // modal and card paragraphs (the DOM's 0.78 to 0.88rem text), over the 1.1 floor

  const state = { visible: false, chrome: null, station: null, modal: null, cards: [], card: null };
  // the niche card: open, whether it is the first ask (no niche chosen yet), and whether this session asked already
  const niche = { open: false, first: false, asked: false, picked: null };
  let nichePanel = null;            // the live card panel while open or fading out
  let nicheOut = [];                // cards fading out after a pick
  const offMenu = [];               // menu / pack subscriptions while mounted
  const safe = (f, d) => { try { return f(); } catch (e) { return d; } };
  const tutorialAhead = () => !!(menu && safe(() => menu.tutorialOpen(), false));
  const chosenId = () => (packs && typeof packs.chosenPackId === 'function' ? safe(() => packs.chosenPackId(), null) : null);
  const packList = () => (packs && Array.isArray(packs.PACKS) ? packs.PACKS : []);
  const packInForce = () => (packs && typeof packs.currentPack === 'function' ? safe(() => packs.currentPack(), null) : null);
  let t = 0;                        // ms on the session frame clock
  let mounted = false;
  let P = null;                     // panels while mounted
  let W = null;                     // marquee + chips widgets
  let offSource = null;
  let chromeDirty = true;
  let modalDirty = true;
  const fade = { marquee: 0, chips: 0, sheet: 0, dock: 0, modal: 0, niche: 0 };
  let modalOut = [];                // { panel, a } modal panels fading out after a close
  const chipDip = [null, null, null];
  let lastChipText = [null, null, null];
  let waking = false;
  let scratch = null;

  const measureCtx = () => {
    if (!scratch) scratch = createCanvas(16, 16).getContext('2d');
    return scratch;
  };
  const panelOpts = (o) => ({ THREE, createCanvas, ...o });

  /** Pin a panel's top edge at topEl (degrees), centred on az, at distanceM. */
  function placeTop(panel, { az = 0, topEl, distanceM }) {
    const hDeg = degOfPx(panel.height);
    panel.placeAt({ az, el: topEl - hDeg / 2, distanceM });
  }

  function clearWidgets(panel) {
    for (const w of [...panel.widgets]) panel.remove(w);
  }

  // ---------------- press paths (always the DOM control's own) ----------------
  function pressItem(it) {
    if (!it || typeof it.press !== 'function') return;
    try { it.press(); } catch (e) { /* the hub reports its own errors */ }
    chromeDirty = true;   // re-read the live on / locked state and the Hourglass value next frame
  }
  function nudge(hg, dir) {
    if (!hg || typeof hg.nudge !== 'function') return;
    try { hg.nudge(dir); } catch (e) { /* ignore */ }
    chromeDirty = true;
  }
  /** Wake up: end the session through session.js's own exit path, then run the DOM button's handler. */
  function wakeUp(it) {
    if (!it || waking) return;
    if (!(xr && xr.presenting)) { pressItem(it); return; }
    waking = true;
    let done = false;
    let offEnd = null;
    let timer = null;
    const run = () => {
      if (done) return;
      done = true; waking = false;
      if (offEnd) { try { offEnd(); } catch (e) { /* ignore */ } }
      if (timer != null) { try { clearTimer(timer); } catch (e) { /* ignore */ } }
      pressItem(it);
    };
    offEnd = typeof xr.on === 'function' ? xr.on('end', run) : null;
    timer = setTimer(run, TIMING.wakeFallbackMs);
    try { endSession(); } catch (e) { run(); }
  }

  // ---------------- build (on mount) ----------------
  function build() {
    const p = {};
    const w = {};
    const S = SIZE;

    // ---- marquee (row 21): the logo art, the text fallback when it 404s, and its line ----
    p.marquee = createPanel(panelOpts({ name: 'xr-warren-marquee', width: S.marquee.w, height: S.marquee.h }));
    w.logo = p.marquee.add(icon({ x: (S.marquee.w - S.marquee.logoW) / 2, y: 0, w: S.marquee.logoW, h: S.marquee.logoH,
      fit: 'contain', radius: 0, visible: false }));
    w.logoName = p.marquee.add(text({ x: 0, y: S.marquee.logoH / 2 - T('title'), w: S.marquee.w, h: T('title') * 2,
      text: '', size: 'title', weight: 800, align: 'center', color: LOOK.cornerName.color, glow: LOOK.cornerName.glow,
      glowBlur: 18, letterSpacing: LOOK.cornerName.letterSpacing, visible: false }));
    w.logoSub = p.marquee.add(paint({ x: 0, y: S.marquee.logoH, w: S.marquee.w, h: S.marquee.h - S.marquee.logoH, key: '',
      draw: (ctx, b) => WR.drawLine(ctx, b.props.key, b.x + b.w / 2, b.y + b.h / 2, { px: T('small'), weight: 500,
        italic: true, color: LOOK.logoSub.color, alpha: LOOK.logoSub.alpha, align: 'center', maxW: b.w }) }));

    // ---- chips (row 22): rank, emotes, gold, right-aligned ----
    p.chips = createPanel(panelOpts({ name: 'xr-warren-chips', width: S.chips.w, height: S.chips.h, maxHz: 30 }));
    w.chips = [0, 1, 2].map(() => p.chips.add(text({ x: 0, y: 0, w: 10, h: S.chips.h, text: '', size: 'small',
      weight: LOOK.chip.weight, color: LOOK.chip.color, bg: LOOK.chip.bg, ring: LOOK.chip.ring, radius: RADII.pill,
      padX: 12, align: 'center', visible: false })));

    // ---- the setup sheet (rows 23 and 25), rebuilt from each chrome record ----
    p.sheet = createPanel(panelOpts({ name: 'xr-warren-sheet', width: S.sheet.w, height: S.sheet.h }));

    // ---- the dock (row 24): the menu's rows (wave 10: niche, skip the tutorial, options), how to play and
    // wake up, stacked from a pinned top edge ----
    const dockRowH = Math.round(T('small') * 1.8);
    p.dock = createPanel(panelOpts({ name: 'xr-warren-dock', width: DOCK_W,
      height: dockRowH * DOCK_MAX_ROWS + px(8) * (DOCK_MAX_ROWS - 1) }));

    p.marquee.placeAt(LAYOUT.marquee);
    p.chips.placeAt(LAYOUT.chips);
    placeTop(p.sheet, LAYOUT.sheet);
    placeTop(p.dock, MENU_LAYOUT.dock);
    for (const k of Object.keys(fade)) fade[k] = 0;
    for (const panel of Object.values(p)) panel.setOpacity(0);
    return { p, w, dockRowH };
  }
  let dockRowH = 0;

  // ---------------- apply the chrome record ----------------
  function applyMarquee(ch) {
    const url = ch && ch.logo;
    const img = url ? images.get(url, () => { chromeDirty = true; }) : null;
    const failed = !url || images.state(url) === false;
    W.logo.set({ visible: !!img, image: img });
    W.logoName.set({ visible: !img && failed, text: (ch && ch.logoAlt) || '' });
    W.logoSub.set({ key: (ch && ch.sub) || '' });
  }

  function applyChips(ch) {
    const chips = (ch && ch.chips) || [];
    const ctx = P.chips.ctx;
    const font = WR.fontStr(T('small'), LOOK.chip.weight);
    const gap = px(8);
    const widths = W.chips.map((_, i) => (chips[i] ? Math.ceil(WR.measure(ctx, chips[i].text, font)) + px(12) * 2 + px(4) : 0));
    let x = SIZE.chips.w;
    for (let i = W.chips.length - 1; i >= 0; i--) {
      const c = chips[i];
      if (!c) { W.chips[i].set({ visible: false }); continue; }
      x -= widths[i];
      W.chips[i].set({ visible: true, x, w: widths[i], text: c.text });
      x -= gap;
      // a balance that just went down dips like the DOM's drain (truthful: only when its text moved)
      if (c.drain && c.text !== lastChipText[i]) chipDip[i] = t;
      lastChipText[i] = c.text;
    }
  }

  function segWidget(it, { x, y, w, h, label, look = null }) {
    const on = !!it.on;
    const lk = look || LOOK.seg;
    return button({ x, y, w, h, label, size: 'small', weight: LOOK.seg.weight, radius: RADII.pill,
      bg: on ? LOOK.segOn.bg : LOOK.seg.bg, ring: on ? LOOK.segOn.ring : (lk.ring || LOOK.seg.ring),
      color: on ? LOOK.segOn.color : (lk.color || LOOK.seg.color), hoverBg: lk.hoverBg || LOOK.seg.hoverBg,
      hoverRing: lk.hoverRing || LOOK.seg.hoverRing, alpha: it.locked ? LOOK.segLockedAlpha : 1, dimDisabled: false,
      onPress: () => pressItem(it) });
  }

  function applySheet(ch) {
    const S = P.sheet;
    clearWidgets(S);
    if (!ch) return;
    const ctx = S.ctx;
    const PW = SIZE.sheet.w;
    const PAD = px(10);
    const inner = PW - PAD * 2;
    const segH = Math.round(T('small') * 1.8);
    const segPad = px(14);
    const gap = px(8);
    const rowGap = px(10);
    const segFont = WR.fontStr(T('small'), LOOK.seg.weight);
    let y = PAD;

    const bg = S.add(paint({ x: 0, y: 0, w: PW, h: 0, key: 'fall-bg',
      draw: (c, b) => plate(c, b.x, b.y, b.w, b.h, { radius: LOOK.fallRadius * CSS_PX, fill: LOOK.fallBg }) }));

    const segRow = (items, look) => {
      const list = (items || []).filter(Boolean).map((it) => {
        const label = WR.clipText(ctx, it.label, segFont, inner - segPad * 2);
        return { it, label, w: Math.max(segH, Math.ceil(WR.measure(ctx, label, segFont)) + segPad * 2) };
      });
      if (!list.length) return;
      const { places, rows } = WR.rowLayout(list.map((e) => e.w), inner, gap);
      list.forEach((e, i) => S.add(segWidget(e.it, { x: PAD + places[i].x, y: y + places[i].row * (segH + gap), w: e.w,
        h: segH, label: e.label, look })));
      y += rows * segH + (rows - 1) * gap + rowGap;
    };

    const capH = Math.round(T('title') * 1.5);
    if (ch.waiting) {
      S.add(WR.glowButton({ x: PAD, y, w: inner, h: capH, label: ch.waiting, size: 'title', weight: LOOK.cap.weight,
        color: LOOK.cap.color, glow: LOOK.cap.glow, letterSpacing: LOOK.cap.letterSpacing }));
      y += capH + rowGap;
    } else {
      if (ch.fall) {
        const cw = Math.min(inner, Math.ceil(WR.measure(ctx, ch.fall.label, WR.fontStr(T('title'), LOOK.cap.weight)) * 1.3) + px(40));
        S.add(WR.glowButton({ x: (PW - cw) / 2, y, w: cw, h: capH, label: ch.fall.label, size: 'title',
          weight: LOOK.cap.weight, color: LOOK.cap.color, glow: LOOK.cap.glow, hoverGlow: LOOK.cap.hoverGlow,
          hoverBg: LOOK.cap.hoverBg, hoverRing: LOOK.cap.hoverRing, letterSpacing: LOOK.cap.letterSpacing,
          onPress: () => pressItem(ch.fall) }));
        y += capH;
      }
      if (ch.dropHint) {
        const hh = Math.round(T('small') * 1.6);
        const dropLabel = headsetWords(ch.dropHint.label);   // wave 12: "click the spiral" reads as the headset's gesture
        const hw = Math.min(inner, Math.ceil(WR.measure(ctx, dropLabel, WR.fontStr(T('small'), LOOK.dropHint.weight)) * 1.15) + px(30));
        S.add(WR.glowButton({ x: (PW - hw) / 2, y, w: hw, h: hh, label: dropLabel, size: 'small',
          weight: LOOK.dropHint.weight, color: LOOK.dropHint.color, hoverColor: LOOK.dropHint.hoverColor,
          glow: LOOK.dropHint.glow, glowBlur: 10, letterSpacing: LOOK.dropHint.letterSpacing, radius: 10,
          hoverBg: 'rgba(232,67,147,0.12)', onPress: () => pressItem(ch.dropHint) }));
        y += hh + rowGap;
      }
      segRow(ch.diffs);
      segRow(ch.lengths);
      const hg = ch.hourglass;
      if (hg) {
        // the Hourglass: minus, the readout, plus (the slider's own 30 s steps through setDur)
        const bw = Math.round(segH * 1.5);
        const rw = Math.max(px(80), Math.ceil(WR.measure(ctx, '1h 59m 30s', WR.fontStr(T('small'), LOOK.dial.weight))) + px(24));
        const total = bw * 2 + rw + gap * 2;
        let x = PAD + (inner - total) / 2;
        const at = Number(hg.value) || 0;
        S.add(button({ x, y, w: bw, h: segH, label: '−', size: 'body', weight: 700, radius: RADII.pill, bg: LOOK.seg.bg,
          ring: LOOK.seg.ring, color: LOOK.seg.color, hoverBg: LOOK.seg.hoverBg, hoverRing: LOOK.seg.hoverRing,
          enabled: at > hg.min, onPress: () => nudge(hg, -1) }));
        x += bw + gap;
        S.add(text({ x, y, w: rw, h: segH, text: String(hg.text || ''), size: 'small', weight: LOOK.dial.weight,
          align: 'center', color: LOOK.dial.color, bg: LOOK.dial.bg, ring: LOOK.dial.ring, radius: RADII.pill, padX: 10 }));
        x += rw + gap;
        S.add(button({ x, y, w: bw, h: segH, label: '+', size: 'body', weight: 700, radius: RADII.pill, bg: LOOK.seg.bg,
          ring: LOOK.seg.ring, color: LOOK.seg.color, hoverBg: LOOK.seg.hoverBg, hoverRing: LOOK.seg.hoverRing,
          enabled: at < hg.max, onPress: () => nudge(hg, 1) }));
        y += segH + rowGap;
      }
      if (ch.roll) segRow([ch.roll], LOOK.roll);
      segRow(ch.presets);
    }
    bg.set({ h: Math.min(SIZE.sheet.h, y) });

    // under the plate: the station note while a station's DOM panes are open, then the hint line (row 25)
    const lineH = Math.round(T('small') * 1.5);
    const lines = [];
    if (state.station) lines.push({ text: STATION_NOTE, alpha: 0.85 });
    const hint = headsetHint(ch.hint, { tutorial: !menu || tutorialAhead() });
    if (hint) lines.push({ text: hint, alpha: LOOK.hint.alpha });
    y += px(4);
    for (const ln of lines) {
      // wave 10: a line longer than the sheet wraps onto a second one instead of being cut with an ellipsis
      const wrapped = WR.wrapRuns(ctx, [{ text: ln.text }], { px: T('small'), weight: 500, italic: true, maxW: PW - PAD * 2 }).slice(0, 2);
      const h = lineH * Math.max(1, wrapped.length);
      if (y + h > SIZE.sheet.h) break;
      S.add(paint({ x: 0, y, w: PW, h, key: ln.text,
        draw: (c, b) => WR.drawLines(c, wrapped, b.x + PAD, b.y, { px: T('small'), lineH, weight: 500, italic: true,
          color: LOOK.hint.color, alpha: ln.alpha, align: 'center', maxW: b.w - PAD * 2 }) }));
      y += h;
    }
  }

  /** The dock's rows, top to bottom: the headset menu's own (wave 10), then the DOM dock's how to play and wake up. */
  function dockRows(ch) {
    const rows = [];
    const pack = packs ? packInForce() : null;
    if (pack) rows.push({ id: 'niche', label: MENU_COPY.niche(pack.name || pack.id), onPress: () => openNiche() });
    if (tutorialAhead()) rows.push({ id: 'skip', label: MENU_COPY.skip, onPress: () => skipTutorial() });
    if (typeof openOptions === 'function') rows.push({ id: 'options', label: MENU_COPY.options, onPress: () => { safe(() => openOptions(), null); } });
    for (const it of ((ch && ch.dock) || [])) {
      if (!it || (it.id !== 'howto' && it.id !== 'exit')) continue;
      rows.push({ id: it.id, label: it.label, dim: !!it.dim, onPress: it.id === 'exit' ? () => wakeUp(it) : () => pressItem(it) });
    }
    return rows.slice(0, DOCK_MAX_ROWS);
  }

  function applyDock(ch) {
    const D = P.dock;
    clearWidgets(D);
    let y = 0;
    for (const it of dockRows(ch)) {
      const dim = !!it.dim;
      const font = WR.fontStr(T('small'), dim ? LOOK.dock.dimWeight : LOOK.dock.weight);
      const bw = Math.min(D.width, Math.ceil(WR.measure(D.ctx, it.label, font)) + px(14) * 2 + px(6));
      const b = D.add(button({ x: 0, y, w: bw, h: dockRowH, label: it.label, size: 'small', weight: dim ? LOOK.dock.dimWeight : LOOK.dock.weight,
        radius: RADII.pill, bg: LOOK.dock.bg, ring: LOOK.dock.ring, color: LOOK.dock.color, hoverBg: LOOK.dock.hoverBg,
        hoverRing: LOOK.dock.hoverRing, alpha: dim ? LOOK.dock.dimAlpha : 1, dimDisabled: false, onPress: it.onPress }));
      b.rowId = it.id;
      y += dockRowH + px(8);
    }
  }

  // ---------------- wave 10: skip the tutorial ----------------
  function skipTutorial() {
    if (!menu || typeof menu.skipTutorial !== 'function') return false;
    const ok = safe(() => menu.skipTutorial(), false);
    chromeDirty = true;   // the row goes, the hint loses her promise
    return ok;
  }

  function applyChrome() {
    chromeDirty = false;
    const ch = state.chrome;
    applyMarquee(ch);
    applyChips(ch);
    applySheet(ch);
    applyDock(ch);
  }

  // ---------------- the modals (rows 27 and 28) ----------------
  /** Lay a modal out on a scratch context: returns { h, blocks, buttons } (blocks paint, buttons are kit widgets). */
  function layoutModal(m) {
    const ctx = measureCtx();
    const MW = SIZE.modal.w;
    const PADX = px(20), PADY = px(18);
    const inner = MW - PADX * 2;
    const paraPx = T(PARA_DEG);
    const paraLine = Math.round(paraPx * 1.4);
    const blocks = [];
    const buttons = [];
    let y = PADY;

    if (m.kind === 'intro') {
      const heroH = 260;
      if (m.hero && images.state(m.hero) !== false) {
        const url = m.hero;
        blocks.push({ y: 0, h: heroH, draw: (c, y0) => {
          const img = images.get(url, () => { modalDirty = true; });
          if (!img) return;
          c.save();
          kit.roundRectPath(c, 0, y0, MW, heroH, (LOOK.modal.radius - 2) * CSS_PX); c.clip();
          drawCover(c, img, 0, y0, MW, heroH, 0);
          c.restore();
        } });
        y = heroH + px(12);
      }
      const titleH = Math.round(T('title') * 1.45);
      const title = m.title;
      blocks.push({ y, h: titleH, draw: (c, y0) => WR.drawLine(c, title, MW / 2, y0 + titleH / 2, { px: T('title'), weight: 800,
        color: LOOK.introTitle.color, glow: LOOK.introTitle.glow, glowBlur: 18 * CSS_PX, align: 'center', maxW: inner }) });
      y += titleH;
      const subH = Math.round(T('small') * 1.5);
      const sub = m.sub;
      blocks.push({ y, h: subH, draw: (c, y0) => WR.drawLine(c, sub, MW / 2, y0 + subH / 2, { px: T('small'), weight: 500,
        italic: true, color: LOOK.introSub.color, alpha: LOOK.introSub.alpha, align: 'center', maxW: inner }) });
      y += subH + px(10);
      const glyphW = Math.round(T('title') * 1.5);   // .wr-intro-glyph: one 1.35rem glyph wide
      const inset = px(8);
      const colX = PADX + inset + glyphW + px(12);
      const colW = MW - colX - PADX - inset;
      for (const r of m.rules || []) {
        const color = `rgb(${r.color})`;
        const top = y;
        let cy = y;
        const verbH = Math.round(T('small') * 1.4);
        if (r.verb) {
          const font = WR.fontStr(T('small'), 700, false, MONO);
          const verb = headsetWords(r.verb);   // wave 12: RIGHT-CLICK reads GRIP in the headset
          const vw = Math.ceil(WR.measure(ctx, verb, font)) + px(8) * 2;
          const at = cy;
          blocks.push({ y: at, h: verbH, draw: (c, y0) => {
            plate(c, colX, y0, vw, verbH, { radius: 6 * CSS_PX, fill: rgbaOf(r.color, 0.2), ring: rgbaOf(r.color, 0.6), ringWidth: 1 * CSS_PX });
            WR.drawLine(c, verb, colX + vw / 2, y0 + verbH / 2, { px: T('small'), weight: 700, family: MONO, color, align: 'center' });
          } });
          cy += verbH + px(4);
        }
        const lines = WR.wrapRuns(ctx, [{ text: headsetWords(r.head), bold: true }, { text: headsetWords(r.rest), bold: false }],
          { px: paraPx, weight: 500, boldWeight: 700, maxW: colW });
        const at = cy;
        blocks.push({ y: at, h: lines.length * paraLine, draw: (c, y0) => WR.drawLines(c, lines, colX, y0,
          { px: paraPx, lineH: paraLine, weight: 500, boldWeight: 700, color: LOOK.introText.color, boldColor: LOOK.introText.bold }) });
        cy += lines.length * paraLine;
        const glyph = r.glyph;
        blocks.push({ y: top, h: T('title') * 1.4, draw: (c, y0) => WR.drawLine(c, glyph, PADX + inset + glyphW / 2,
          y0 + T('title') * 0.7, { px: T('title'), weight: 400, color, align: 'center' }) });
        y = cy + px(12);
      }
      y += px(8);
      if (m.go) {
        const bh = Math.round(T('body') * 2.1);
        const bw = Math.round(inner * 0.8);
        buttons.push(button({ x: (MW - bw) / 2, y, w: bw, h: bh, label: m.go.label, size: 'body', weight: LOOK.introBtn.weight,
          radius: LOOK.introBtn.radius, bg: LOOK.introBtn.fill, ring: null, hoverBg: LOOK.introBtn.fill,
          hoverRing: 'rgba(255,255,255,0.6)', color: LOOK.introBtn.color, onPress: () => pressItem(m.go) }));
        y += bh;
      }
      y += PADY;
    } else if (m.kind === 'howto') {
      const stepH = Math.round(T('small') * 1.4);
      const stepText = m.stepText || '';
      blocks.push({ y, h: stepH, draw: (c, y0) => WR.drawLine(c, stepText, PADX, y0 + stepH / 2, { px: T('small'), weight: 500,
        family: MONO, color: LOOK.howtoStep.color, letterSpacing: LOOK.howtoStep.letterSpacing, maxW: inner }) });
      y += stepH;
      const titleH = Math.round(T('title') * 1.5);
      const title = (m.card && m.card.title) || '';
      blocks.push({ y, h: titleH, draw: (c, y0) => WR.drawLine(c, title, PADX, y0 + titleH / 2, { px: T('title'), weight: 800,
        color: '#ffffff', maxW: inner }) });
      y += titleH;
      if (m.image && images.state(m.image) !== false) {
        const imgH = 260;
        const url = m.image;
        blocks.push({ y, h: imgH, draw: (c, y0) => {
          const img = images.get(url, () => { modalDirty = true; });
          if (img) drawContain(c, img, PADX, y0, inner, imgH, 10 * CSS_PX);
        } });
        y += imgH + px(14);
      }
      const emojiW = px(30);
      for (const line of (m.card && m.card.lines) || []) {
        const color = line.color ? `rgb(${line.color})` : null;
        const tx = line.emoji ? PADX + emojiW + px(12) : PADX;
        const runs = [];
        if (line.lead) runs.push({ text: `${line.lead}  `, bold: true, color: color || LOOK.howtoText.color });
        for (const r of WR.parseBold(line.body)) runs.push(r);
        const lines = WR.wrapRuns(ctx, runs, { px: paraPx, weight: 500, boldWeight: 700, maxW: MW - PADX - tx });
        const at = y;
        if (line.emoji) {
          const emoji = line.emoji;
          blocks.push({ y: at, h: paraLine, draw: (c, y0) => WR.drawLine(c, emoji, PADX + emojiW / 2, y0 + paraLine / 2,
            { px: T('body'), weight: 400, color: color || '#ffffff', align: 'center' }) });
        }
        blocks.push({ y: at, h: lines.length * paraLine, draw: (c, y0) => WR.drawLines(c, lines, tx, y0,
          { px: paraPx, lineH: paraLine, weight: 500, boldWeight: 700, color: LOOK.howtoText.color, boldColor: LOOK.howtoText.bold }) });
        y += lines.length * paraLine + px(10);
      }
      // the dots
      const dot = px(8), dg = px(8);
      const count = m.count | 0, on = m.step | 0;
      y += px(6);
      const dotsW = count * dot + Math.max(0, count - 1) * dg;
      blocks.push({ y, h: dot, draw: (c, y0) => {
        for (let i = 0; i < count; i++) {
          const x = (MW - dotsW) / 2 + i * (dot + dg);
          plate(c, x, y0, dot, dot, { radius: dot / 2, fill: i === on ? LOOK.dot.on : LOOK.dot.off });
        }
      } });
      y += dot + px(12);
      // back / next (or done): the .sf-btn pair
      const bh = Math.round(T('body') * 1.9);
      const navFont = WR.fontStr(T('body'), 600);
      if (m.back && m.back.shown) {
        const bw = Math.ceil(WR.measure(ctx, m.back.label, navFont)) + px(22) * 2;
        buttons.push(button({ x: PADX, y, w: bw, h: bh, label: m.back.label, size: 'body', onPress: () => pressItem(m.back) }));
      }
      if (m.next) {
        const bw = Math.ceil(WR.measure(ctx, m.next.label, navFont)) + px(22) * 2;
        buttons.push(button({ x: MW - PADX - bw, y, w: bw, h: bh, label: m.next.label, size: 'body', primary: true,
          onPress: () => pressItem(m.next) }));
      }
      y += bh + PADY;
    }
    return { h: Math.round(y), blocks, buttons };
  }

  function buildModal(m) {
    const lay = layoutModal(m);
    const MW = SIZE.modal.w;
    const H = Math.max(2, Math.min(SIZE.modal.maxH, lay.h));
    const panel = createPanel(panelOpts({ name: `xr-warren-modal-${m.kind}`, width: MW, height: H, renderOrder: 24 }));
    // Never strand the player: if the text runs longer than the tallest sheet, the buttons keep their place at
    // the foot and the text above them is cut, so the way on (take me down, next, done) is always there.
    const shift = Math.max(0, lay.h - H);
    for (const b of lay.buttons) b.set({ y: b.y - shift });
    const cutY = shift && lay.buttons.length ? Math.min(...lay.buttons.map((b) => b.y)) - px(6) : H;
    panel.add(paint({ x: 0, y: 0, w: MW, h: H, key: m, draw: (c) => {
      plate(c, 0, 0, MW, H, { radius: LOOK.modal.radius * CSS_PX, fill: LOOK.modal.bg });
      c.save();
      kit.roundRectPath(c, 0, 0, MW, cutY, 0);
      c.clip();
      for (const b of lay.blocks) if (b.y < cutY) b.draw(c, b.y);
      c.restore();
      plate(c, 0, 0, MW, H, { radius: LOOK.modal.radius * CSS_PX, ring: LOOK.modal.ring, ringWidth: LOOK.modal.ringW * CSS_PX });
    } }));
    for (const b of lay.buttons) panel.add(b);
    placeTop(panel, LAYOUT.modal);
    return { panel, laidOutH: lay.h };
  }

  function applyModal() {
    modalDirty = false;
    const m = state.modal;
    const old = P.modal;
    if (old && (!m || old.kind !== m.kind)) {
      modalOut.push({ panel: old.panel, a: fade.modal });
      old.panel.unbindRays();
      P.modal = null;
    } else if (old) {
      old.panel.dispose();   // the same modal moved on a step (or its art landed): redraw in place, no fade
      P.modal = null;
    }
    if (!m) return;
    const built = buildModal(m);
    P.modal = { kind: m.kind, panel: built.panel, laidOutH: built.laidOutH };
    if (xr && xr.rigLocked) xr.rigLocked.add(built.panel.mesh);
    if (xr) built.panel.bindRays(xr);
    if (!old || old.kind !== m.kind) fade.modal = 0;
    built.panel.setOpacity(smooth(fade.modal));
  }

  // ---------------- unlock cards (row 26) ----------------
  function buildCard(data) {
    const ctx = measureCtx();
    const CW = SIZE.card.w;
    const PAD = px(15);
    const acc = data.accent || '232,67,147';
    const iconBox = px(54);
    const paraPx = T(PARA_DEG);
    const paraLine = Math.round(paraPx * 1.4);
    const colX = PAD + iconBox + px(12);
    const colW = CW - colX - PAD;
    const ribbonH = Math.round(T('small') * 1.4);
    const titleLines = WR.wrapRuns(ctx, [{ text: data.title || '', bold: true }], { px: T('body'), boldWeight: 800, maxW: colW });
    const titleLine = Math.round(T('body') * 1.3);
    const descLines = data.desc ? WR.wrapRuns(ctx, [{ text: data.desc }], { px: paraPx, weight: 500, maxW: colW }) : [];
    const flavLines = data.flavor ? WR.wrapRuns(ctx, [{ text: data.flavor }], { px: paraPx, weight: 500, italic: true, maxW: colW }) : [];
    const ctxLines = data.context ? WR.wrapRuns(ctx, [{ text: `→ ${data.context}` }], { px: paraPx, weight: 500, maxW: colW }) : [];
    const textH = titleLines.length * titleLine + (descLines.length ? px(4) + descLines.length * paraLine : 0)
      + (flavLines.length ? px(6) + flavLines.length * paraLine : 0) + (ctxLines.length ? px(8) + ctxLines.length * paraLine : 0);
    const rowY = PAD + ribbonH + px(9);
    const H = Math.round(rowY + Math.max(iconBox, textH) + PAD);
    const panel = createPanel(panelOpts({ name: 'xr-warren-card', width: CW, height: H, renderOrder: 21 }));
    const artUrl = data.art || null;
    panel.add(paint({ x: 0, y: 0, w: CW, h: H, key: data, draw: (c) => {
      plate(c, 0, 0, CW, H, { radius: LOOK.unlock.radius * CSS_PX, fill: LOOK.unlock.bg, ring: rgbaOf(acc, LOOK.unlock.ringAlpha),
        ringWidth: LOOK.unlock.ring * CSS_PX });
      WR.drawLine(c, data.ribbon || '', PAD, PAD + ribbonH / 2, { px: T('small'), weight: 700, family: MONO, color: `rgb(${acc})`,
        letterSpacing: 0.06, maxW: CW - PAD * 2 });
      // the icon: art cover-fit in its tinted frame, the glyph when there is none or it fails
      plate(c, PAD, rowY, iconBox, iconBox, { radius: LOOK.icon.radius * CSS_PX, fill: rgbaOf(acc, LOOK.icon.bgAlpha) });
      const img = artUrl ? images.get(artUrl, () => panel.invalidate()) : null;
      if (img) drawCover(c, img, PAD, rowY, iconBox, iconBox, LOOK.icon.radius * CSS_PX);
      else if (!artUrl || images.state(artUrl) === false) {
        WR.drawLine(c, data.glyph || '◈', PAD + iconBox / 2, rowY + iconBox / 2, { px: T('hero'), weight: 400, color: '#ffffff', align: 'center' });
      }
      plate(c, PAD, rowY, iconBox, iconBox, { radius: LOOK.icon.radius * CSS_PX, ring: rgbaOf(acc, LOOK.icon.ringAlpha),
        ringWidth: LOOK.icon.ring * CSS_PX });
      let ty = rowY;
      WR.drawLines(c, titleLines, colX, ty, { px: T('body'), lineH: titleLine, boldWeight: 800, color: LOOK.unlock.title });
      ty += titleLines.length * titleLine;
      if (descLines.length) { ty += px(4); WR.drawLines(c, descLines, colX, ty, { px: paraPx, lineH: paraLine, color: LOOK.unlock.desc }); ty += descLines.length * paraLine; }
      if (flavLines.length) { ty += px(6); WR.drawLines(c, flavLines, colX, ty, { px: paraPx, lineH: paraLine, italic: true, color: LOOK.unlock.flavor }); ty += flavLines.length * paraLine; }
      if (ctxLines.length) { ty += px(8); WR.drawLines(c, ctxLines, colX, ty, { px: paraPx, lineH: paraLine, color: rgbaOf(acc, LOOK.unlock.contextAlpha) }); }
    } }));
    panel.placeAt(LAYOUT.card);
    return panel;
  }

  // ---------------- wave 10: the niche card ----------------
  /** Open the card (the dock's niche row, or the first ask). Built fresh each time so the pack in force is marked. */
  function openNiche({ first = false } = {}) {
    if (!packs || !mounted || !packList().length) return false;
    if (nichePanel) { nicheOut.push({ panel: nichePanel, a: fade.niche }); nichePanel.unbindRays(); nichePanel = null; }
    const built = createNicheCard({ THREE, kit, WR, packs: packList(), currentId: first ? null : chosenId(),
      onPick: pickNiche, createCanvas });
    nichePanel = built.panel;
    placeTop(nichePanel, MENU_LAYOUT.niche);
    if (xr && xr.rigLocked) xr.rigLocked.add(nichePanel.mesh);
    if (xr) nichePanel.bindRays(xr);
    fade.niche = 0;
    nichePanel.setOpacity(0);
    niche.open = true; niche.first = !!first; niche.asked = true;
    return true;
  }
  function closeNiche() {
    if (!nichePanel) { niche.open = false; return; }
    nicheOut.push({ panel: nichePanel, a: fade.niche });
    nichePanel.unbindRays();
    nichePanel = null;
    niche.open = false;
  }
  /** One press on a cell: the pack is chosen (webhost/packs.js choosePack tells every listener) and the card goes. */
  function pickNiche(id) {
    if (!niche.open) return;
    if (packs && typeof packs.choosePack === 'function') safe(() => packs.choosePack(id), null);
    niche.picked = id;
    closeNiche();
    chromeDirty = true;   // the dock's niche row shows the new name
  }

  // ---------------- the seam ----------------
  function handle(type, data) {
    switch (type) {
      case 'visible':
        state.visible = !!data;
        break;
      case 'chrome':
        state.chrome = data || null;
        chromeDirty = true;
        break;
      case 'station':
        state.station = data || null;
        chromeDirty = true;   // the note under the setup
        break;
      case 'modal':
        state.modal = data || null;
        modalDirty = true;
        break;
      case 'unlockCard':
        // a card is a moment: it queues only while the headset is up (the flat page shows its own)
        if (mounted && data) { state.cards.push(data); while (state.cards.length > 12) state.cards.shift(); }
        break;
      default: break;
    }
  }

  function prime(src) {
    if (!src || typeof src.snapshot !== 'function') return;
    const s = src.snapshot() || {};
    state.visible = !!s.visible;
    state.chrome = s.chrome || null;
    state.station = s.station || null;
    state.modal = s.modal || null;
    chromeDirty = true; modalDirty = true;
  }

  function setSource(src) {
    if (offSource) { try { offSource(); } catch (e) { /* ignore */ } offSource = null; }
    source = src || null;
    if (!source) {
      state.visible = false; state.chrome = null; state.station = null; state.modal = null;
      chromeDirty = true; modalDirty = true;
      return;
    }
    prime(source);
    if (typeof source.observe === 'function') offSource = source.observe(handle);
  }

  // ---------------- lifecycle ----------------
  function mount() {
    if (mounted) return;
    const built = build();
    P = built.p; W = built.w; dockRowH = built.dockRowH;
    P.modal = null;
    const parent = xr && xr.rigLocked;
    for (const k of ['marquee', 'chips', 'sheet', 'dock']) if (parent) parent.add(P[k].mesh);
    if (xr) { P.sheet.bindRays(xr); P.dock.bindRays(xr); }
    mounted = true;
    chromeDirty = true; modalDirty = true;
    state.cards = []; state.card = null;
    // wave 10: a skip, a replay or a pick elsewhere re-reads the dock's rows and the hint
    const dirty = () => { chromeDirty = true; };
    if (menu && typeof menu.onChange === 'function') offMenu.push(safe(() => menu.onChange(dirty), null));
    if (packs && typeof packs.onPack === 'function') offMenu.push(safe(() => packs.onPack(dirty), null));
    niche.open = false; niche.first = false; niche.asked = false; niche.picked = null;
    tick(0);
  }

  function unmount() {
    if (!mounted) return;
    mounted = false;
    while (offMenu.length) { const off = offMenu.pop(); if (typeof off === 'function') safe(off, null); }
    if (nichePanel) { nichePanel.dispose(); nichePanel = null; }
    for (const o of nicheOut) o.panel.dispose();
    nicheOut = [];
    niche.open = false;
    for (const k of ['marquee', 'chips', 'sheet', 'dock']) P[k].dispose();
    if (P.modal) P.modal.panel.dispose();
    for (const o of modalOut) o.panel.dispose();
    modalOut = [];
    if (state.card) { state.card.panel.dispose(); state.card = null; }
    state.cards = [];
    P = null; W = null;
  }

  const stepFade = (key, on, dt) => {
    const k = (dt * 1000) / TIMING.fadeMs;
    fade[key] = clamp01(fade[key] + (on ? k : -k));
    return smooth(fade[key]);
  };

  /** One session frame: dt in seconds (the xr 'frame' event). Applies changes, runs fades, redraws dirty panels. */
  function tick(dt) {
    const step = Math.max(0, Math.min(0.1, Number(dt) || 0));
    t += step * 1000;
    if (!mounted) return;
    if (chromeDirty) applyChrome();
    if (modalDirty) applyModal();

    // wave 10: the niche card is the first thing the menu shows while no niche was ever chosen (one press picks),
    // and it goes with the Warren when a descent begins
    if (packs && !niche.open && niche.picked == null && state.visible && !state.modal && chosenId() == null) openNiche({ first: true });
    if (niche.open && !state.visible) closeNiche();
    if (nichePanel) {
      nichePanel.setOpacity(stepFade('niche', state.visible && niche.open && !state.modal, step));
      if (nichePanel.mesh.visible) nichePanel.update(t);
    }
    nicheOut = nicheOut.filter((o) => {
      o.a = clamp01(o.a - (step * 1000) / TIMING.fadeMs);
      o.panel.setOpacity(smooth(o.a));
      if (o.a <= 0) { o.panel.dispose(); return false; }
      o.panel.update(t);
      return true;
    });

    const chromeOn = state.visible && !state.modal && !niche.open;
    P.marquee.setOpacity(stepFade('marquee', chromeOn && !state.station, step));
    const chipsA = stepFade('chips', chromeOn, step);
    P.chips.setOpacity(chipsA);
    P.sheet.setOpacity(stepFade('sheet', chromeOn, step));
    P.dock.setOpacity(stepFade('dock', chromeOn, step));
    const modalA = stepFade('modal', state.visible && !!state.modal, step);
    if (P.modal) P.modal.panel.setOpacity(modalA);
    modalOut = modalOut.filter((o) => {
      o.a = clamp01(o.a - (step * 1000) / TIMING.fadeMs);
      o.panel.setOpacity(smooth(o.a));
      if (o.a <= 0) { o.panel.dispose(); return false; }
      o.panel.update(t);
      return true;
    });

    // chip drain dips (feel-hub.css hubDrain, as opacity only)
    W.chips.forEach((w, i) => {
      const at = chipDip[i];
      if (at == null) return;
      const age = t - at;
      if (age >= TIMING.drainMs) { chipDip[i] = null; w.set({ alpha: 1 }); return; }
      w.set({ alpha: Math.round(drainAlpha(age) * 100) / 100 });
    });

    // unlock cards: one at a time while the Warren is up, each 4.5 s on this clock
    if (!state.card && state.visible && state.cards.length) {
      const data = state.cards.shift();
      const panel = buildCard(data);
      if (xr && xr.rigLocked) xr.rigLocked.add(panel.mesh);
      state.card = { data, panel, born: t };
    }
    if (state.card) {
      const c = state.card;
      const life = TIMING.cardMs + TIMING.cardOutMs;
      // the Warren left (a descent began): the card on show eases out now rather than over the countdown
      if (!state.visible && t - c.born < TIMING.cardMs) c.born = t - TIMING.cardMs;
      const age = t - c.born;
      if (age >= life) { c.panel.dispose(); state.card = null; }
      else {
        // fades in over 0.22 s, starts out at 4.5 s, gone by 4.8 s (nextUnlockCard + .wr-unlock)
        const a = age < TIMING.cardMs ? lifeAlpha(age, TIMING.cardMs + 1, TIMING.cardInMs, 1)
          : clamp01(1 - (age - TIMING.cardMs) / (TIMING.cardOutMs * 0.75));
        c.panel.setOpacity(a);
        if (c.panel.mesh.visible) c.panel.update(t);
      }
    }

    for (const k of ['marquee', 'chips', 'sheet', 'dock']) if (P[k].mesh.visible) P[k].update(t);
    if (P.modal && P.modal.panel.mesh.visible) P.modal.panel.update(t);
  }

  return {
    mount, unmount, tick, handle, setSource,
    openNiche: () => openNiche({ first: false }),
    skipTutorial,
    get panels() { return P; },
    get widgets() { return W; },
    get mounted() { return mounted; },
    get waking() { return waking; },
    /** wave 10: { open, first, asked, picked } and the live card panel (or null) */
    get niche() { return niche; },
    get nichePanel() { return nichePanel; },
    /** panels beside the fixed four, for probes: the niche card while it is up */
    extra: () => (nichePanel ? { niche: nichePanel } : {}),
    state,
  };
}

/**
 * The headset's own option picker (engine/xr/hands/picker.js, which a thumbstick press opens) as the dock's
 * options row opens it. session.js keeps its hands core private; installXR returns that core again to a second
 * caller while one is live (its first line), so the row reaches the very picker the stick toggles. Only while a
 * session presents, where the core is sure to exist. Returns the toggle, or null.
 */
export function pickerToggle(session, xr) {
  return () => {
    if (!xr || !xr.presenting || !session || typeof session.installXR !== 'function') return false;
    let core = null;
    try { core = session.installXR({}); } catch (e) { core = null; }
    const picker = core && core.hands && core.hands.picker;
    if (!picker || typeof picker.toggle !== 'function') return false;
    return picker.toggle(null);   // no owner: whichever stick moves drives it, as when its opener lets go
  };
}

/**
 * Wire an xr session (the engine/xr/session.js contract) to the live Warren: follow it at once, mount on
 * 'start', draw on 'frame', unmount on 'end'. Returns { dispose, presenter }.
 */
export function installXrWarren({ THREE, kit, xr, onSource = onWarren, ...opts } = {}) {
  if (!xr || typeof xr.on !== 'function') return null;
  const presenter = createXrWarren({ THREE, kit, xr, ...opts });
  let offFrame = null;
  const offSrc = onSource((w) => presenter.setSource(w));
  const onStart = () => {
    presenter.mount();
    if (!offFrame) offFrame = xr.on('frame', (dt) => presenter.tick(dt));
  };
  const onEnd = () => {
    if (offFrame) { try { offFrame(); } catch (e) { /* ignore */ } offFrame = null; }
    presenter.unmount();
  };
  const offStart = xr.on('start', onStart);
  const offEnd = xr.on('end', onEnd);
  if (xr.presenting) onStart();
  return {
    presenter,
    dispose() {
      onEnd();
      presenter.setSource(null);
      for (const off of [offSrc, offStart, offEnd]) { try { if (typeof off === 'function') off(); } catch (e) { /* ignore */ } }
    },
  };
}

/** The host menu registry (engine/xr/ui/hostMenu.js) in the shape createXrWarren's `menu` takes. */
export function menuFromRegistry(hm) {
  if (!hm) return null;
  return { tutorialOpen: () => hm.tutorialOpen(), skipTutorial: () => hm.skipTutorial(), onChange: (fn) => hm.onHostMenu(fn) };
}

let installed = null;
/**
 * Loaded by warren.js on the web page only: bring in three, the session and the kit, then follow the Warren.
 * Wave 10: also the niche packs (webhost/packs.js), the browser host's menu calls (engine/xr/ui/hostMenu.js) and
 * the option picker toggle, each optional: a failed import leaves that row out and the menu as it was.
 */
export async function autoInstall() {
  if (installed) return installed;
  installed = (async () => {
    const [THREE, session, kit, packs, hm] = await Promise.all([
      import('three'),
      import('../engine/xr/session.js'),
      import('../engine/xr/ui/index.js'),
      import('../webhost/packs.js').catch(() => null),
      import('../engine/xr/ui/hostMenu.js').catch(() => null),
    ]);
    const xr = session && session.xr;
    if (!xr) return null;
    return installXrWarren({ THREE, kit, xr, packs, menu: menuFromRegistry(hm), openOptions: pickerToggle(session, xr) });
  })().catch(() => null);
  return installed;
}
