/* ============================================================================
 * engine/xr/hands/picker.js - the in-headset option picker (VR wave 9, lane H).
 *
 * The owner chooses between looks and feels IN the headset, never by reading
 * a list: pressing a thumbstick opens a small card in xr.rigLocked, a little
 * below eye height in front of where the head faces, listing every option the
 * other lanes registered through engine/xr/switches.js (listOptions()) with
 * its current choice. While it is open the stick that opened it steps: up and
 * down move the highlight, left and right step the highlighted option's choice
 * through cycleOption (saved, listeners told), and session.js leaves the fall
 * speed alone. Pointing a ray at a row and pulling the trigger also picks that
 * row and steps it. Pressing the stick again closes the card. It shows only
 * what is registered; with nothing registered it says so.
 *
 * Wave 9b (lane K): sliders. Every slider registered through switches.js
 * range() (listRanges(); today the fall speed) comes first, as a row with its
 * label, its number and a bar. Left and right move it one stop through
 * stepRange (saved, listeners told, so the fall changes live while the card is
 * open); a trigger on a slider row only highlights it. The top quarter of every
 * bar is drawn in a warmer colour, the comfort end shown without words. The
 * bars are painted into the same canvas as the rows, so they add no draw call.
 *
 * The card fades in and out over 300 ms (the headset's floor for any change),
 * is built on first open from engine/xr/ui (one canvas-texture quad, one draw
 * call, redrawn only when a value changes) and is freed by dispose().
 * ==========================================================================*/

import { createStepper } from './input.js';

const DIST_M = 0.85;          // in front of the head
const DROP_M = 0.14;          // a little below eye height
const FADE_S = 0.3;
const W_PX = 1150;
const PAD = 40;
// the slider bar, in canvas pixels inside its row: it starts after the number and runs to the row's right edge
const BAR_NUM_W = 330;        // room on the sub line for "‹  2.00×  ›"
export const BAR_WARM_FROM = 0.75;   // the top quarter of a bar is the warm end
const BAR_COOL = ['#7ae0ff', '#b0f0ff'];           // theme COLORS.focusFill (.cf-focus-fill)
const BAR_WARM = ['#ff9a3d', '#ff5a28'];           // theme COLORS.heatFill (.cf-heat-fill)
const BAR_WARM_TRACK = 'rgba(255, 140, 60, 0.32)'; // the warm end of the empty track

const fmt = (v) => (Math.round(v * 100) / 100).toFixed(2);

/**
 * createPicker({ THREE, xr, kit, switches, createCanvas? })
 * kit = engine/xr/ui exports; switches = engine/xr/switches.js exports.
 * Returns { open(hand), close(), toggle(hand), stick(hand, x, y, dt), tick(dt, nowMs), get isOpen,
 *   get owner, get highlight, rows(), bars(), dispose(), panel() }.
 */
export function createPicker({ THREE, xr, kit, switches, createCanvas } = {}) {
  let panel = null, title = null, listW = null, barsW = null, hint = null, builtFor = -1;
  let open = false, owner = null, hi = 0, alpha = 0, removeRay = null;
  let rowHpx = 0, rowStep = 0;
  const offs = [];
  const stepX = createStepper({ delay: 0.45, repeat: 0.35 });
  const stepY = createStepper({ delay: 0.45, repeat: 0.3 });

  const opts = () => { try { return switches.listOptions(); } catch (e) { return []; } };
  const sliders = () => { try { return typeof switches.listRanges === 'function' ? switches.listRanges() : []; } catch (e) { return []; } };
  // the rows, top to bottom: sliders first, then the options
  const entries = () => [
    ...sliders().map((r) => ({ kind: 'range', ...r })),
    ...opts().map((o) => ({ kind: 'option', ...o })),
  ];

  function drawBars(ctx, w) {
    const { CSS_PX, COLORS, roundRectPath, plate } = kit;
    for (const b of w.props.key || []) {
      const y = w.y + b.row * rowStep;
      const pad = 10 * CSS_PX;                       // the list's own inset when a row has a plate
      const x0 = w.x + pad + BAR_NUM_W;
      const x1 = w.x + w.w - pad - 8 * CSS_PX;
      const bw = x1 - x0;
      const bh = Math.round(kit.textPx('small') * 0.42);
      const cy = y + rowHpx * 0.74;
      const top = cy - bh / 2;
      const xw = x0 + bw * BAR_WARM_FROM;
      const fx = x0 + bw * b.frac;
      ctx.save();
      ctx.globalAlpha = b.hot ? 1 : 0.8;
      plate(ctx, x0, top, bw, bh, { radius: bh / 2, fill: COLORS.barTrack, ring: COLORS.barRing, ringWidth: 1 * CSS_PX });
      ctx.save();
      roundRectPath(ctx, x0, top, bw, bh, bh / 2);
      ctx.clip();
      ctx.fillStyle = BAR_WARM_TRACK;
      ctx.fillRect(xw, top, x1 - xw, bh);
      if (fx > x0) {
        const g = ctx.createLinearGradient(x0, 0, xw, 0);
        g.addColorStop(0, BAR_COOL[0]); g.addColorStop(1, BAR_COOL[1]);
        ctx.fillStyle = g;
        ctx.fillRect(x0, top, Math.min(fx, xw) - x0, bh);
      }
      if (fx > xw) {
        const g = ctx.createLinearGradient(xw, 0, x1, 0);
        g.addColorStop(0, BAR_WARM[0]); g.addColorStop(1, BAR_WARM[1]);
        ctx.fillStyle = g;
        ctx.fillRect(xw, top, fx - xw, bh);
      }
      ctx.restore();
      // the knob at the value
      const r = bh * 0.95;
      ctx.beginPath();
      ctx.arc(Math.max(x0 + r * 0.5, Math.min(x1 - r * 0.5, fx)), cy, r, 0, Math.PI * 2);
      ctx.fillStyle = COLORS.hudText;
      ctx.fill();
      ctx.lineWidth = 1.5 * CSS_PX;
      ctx.strokeStyle = b.hot ? COLORS.pink : 'rgba(0, 0, 0, 0.45)';
      ctx.stroke();
      ctx.restore();
    }
  }

  function build(n) {
    if (panel) { panel.dispose(); panel = null; }
    const { textPx, COLORS } = kit;
    const rowH = Math.round(textPx('body') * 1.45 + textPx('small') * 1.1);
    const gap = 10;
    rowHpx = rowH; rowStep = rowH + gap;
    const titleH = Math.round(textPx('title') * 1.4);
    const hintH = Math.round(textPx('small') * 1.5);
    const rows = Math.max(1, n);
    const H = PAD + titleH + rows * (rowH + gap) + hintH * 2 + PAD;
    panel = kit.createPanel({ THREE, width: W_PX, height: H, name: 'xr-picker', background: 'card', overlay: true,
      renderOrder: 40, createCanvas });   // over every HUD and voice card (20 to 31): the owner called it up
    title = panel.add(kit.text({ x: PAD, y: PAD, w: W_PX - PAD * 2, h: titleH, text: 'options', size: 'title',
      color: COLORS.hudText, align: 'center' }));
    listW = panel.add(kit.list({ x: PAD, y: PAD + titleH, w: W_PX - PAD * 2, h: rows * (rowH + gap), items: [], rowH, gap: gap / kit.CSS_PX,
      rowBg: 'rgba(255, 255, 255, 0.04)', onPick: (row) => pickRow(row) }));
    // the slider bars, painted over their rows in the same canvas (no extra draw call) and invisible to rays,
    // so a ray on a slider row still reaches the list under it
    barsW = panel.add(kit.paint({ x: PAD, y: PAD + titleH, w: W_PX - PAD * 2, h: rows * (rowH + gap), key: [], draw: drawBars }));
    barsW.hit = () => null;
    // two short lines: one long one does not fit the card at the small text size
    hint = panel.add(kit.text({ x: PAD, y: H - PAD - hintH * 2, w: W_PX - PAD * 2, h: hintH, size: 'small', align: 'center',
      text: 'stick up / down picks, left / right changes', color: COLORS.toast }));
    panel.add(kit.text({ x: PAD, y: H - PAD - hintH, w: W_PX - PAD * 2, h: hintH, size: 'small', align: 'center',
      text: 'press the stick again to close', color: COLORS.toast }));
    panel.mesh.visible = false;
    panel.setOpacity(0);
    builtFor = n;
  }

  function refresh() {
    if (!panel) return;
    const list = entries();
    if (!list.length) {
      listW.set({ items: [{ text: 'nothing to choose yet', sub: 'no option is registered in this build', alpha: 0.7 }] });
      barsW.set({ key: [] });
      return;
    }
    hi = Math.max(0, Math.min(list.length - 1, hi));
    const bars = [];
    listW.set({ items: list.map((o, i) => {
      if (o.kind === 'range') {
        const span = o.max - o.min;
        bars.push({ row: i, name: o.name, value: o.value, frac: span > 0 ? (o.value - o.min) / span : 0, hot: i === hi });
        return i === hi
          ? { key: `range:${o.name}`, text: o.label, sub: `‹  ${fmt(o.value)}×  ›`, ring: kit.COLORS.pink, bg: kit.COLORS.btnHoverBg }
          : { key: `range:${o.name}`, text: o.label, sub: `${fmt(o.value)}×`, alpha: 0.8 };
      }
      const k = o.choices.indexOf(o.value);
      const pos = `${k + 1} of ${o.choices.length}`;
      const label = o.label || o.name;   // wave 10: an option may carry a label (switches.option's fourth argument)
      return i === hi
        ? { text: label, sub: `‹  ${o.value}  ›     ${pos}`, ring: kit.COLORS.pink, bg: kit.COLORS.btnHoverBg }
        : { text: label, sub: `${o.value}     ${pos}`, alpha: 0.8 };
    }) });
    barsW.set({ key: bars });
  }

  function stepChoice(dir) {
    const o = entries()[hi];
    if (!o) return null;
    const v = o.kind === 'range' ? switches.stepRange(o.name, dir) : switches.cycleOption(o.name, dir);
    refresh();
    return v;
  }

  // a trigger on a row: an option steps, a slider is only highlighted (the stick moves it)
  function pickRow(row) {
    hi = row;
    const o = entries()[row];
    if (o && o.kind === 'range') { refresh(); return; }
    stepChoice(1);
  }

  function placeInFront() {
    // rig space: the head is a child of the rig; rigLocked is fixed in the rig (session.js never moves it)
    const h = xr.head, m = panel.mesh;
    const fx = new THREE.Vector3(0, 0, -1).applyQuaternion(h.quaternion);
    let yaw = Math.atan2(-fx.x, -fx.z);
    if (!isFinite(yaw)) yaw = 0;
    const base = xr.rigLocked ? xr.rigLocked.position : null;
    m.position.set(
      h.position.x - Math.sin(yaw) * DIST_M - (base ? base.x : 0),
      h.position.y - DROP_M - (base ? base.y : 0),
      h.position.z - Math.cos(yaw) * DIST_M - (base ? base.z : 0));
    m.rotation.order = 'YXZ';
    m.rotation.set(-Math.atan2(DROP_M, DIST_M), yaw, 0);
    const s = kit.scaleForDistance(Math.hypot(DIST_M, DROP_M));
    m.scale.set(s, s, s);
  }

  function subscribe() {
    unsubscribe();
    for (const o of opts()) offs.push(switches.onOption(o.name, () => refresh()));
    if (typeof switches.onRange === 'function') for (const r of sliders()) offs.push(switches.onRange(r.name, () => refresh()));
  }
  function unsubscribe() { while (offs.length) { const f = offs.pop(); try { f(); } catch (e) { /* ignore */ } } }

  function doOpen(hand) {
    const n = entries().length;
    if (!panel || builtFor !== Math.max(1, n)) build(Math.max(1, n));
    if (!panel.mesh.parent) (xr.rigLocked || xr.rig).add(panel.mesh);
    open = true; owner = hand || null;
    stepX.reset(); stepY.reset();
    placeInFront();
    subscribe();
    refresh();
    panel.setVisible(true);
    removeRay = panel.bindRays(xr);
  }
  function doClose() {
    open = false; owner = null;
    unsubscribe();
    if (panel) panel.unbindRays();
    removeRay = null;
  }

  return {
    open: (hand) => { if (!open) doOpen(hand); },
    close: () => { if (open) doClose(); },
    toggle(hand) { if (open) doClose(); else doOpen(hand); return open; },
    /** The owning hand's stick while open: y moves the highlight (forward = up), x steps the choice or the slider. */
    stick(hand, x, y, dt) {
      if (!open || (owner && hand && hand !== owner)) return;
      const n = entries().length;
      const dy = stepY.step(-y, dt);
      if (dy && n) { hi = ((hi - dy) % n + n) % n; refresh(); }
      const dx = stepX.step(x, dt);
      if (dx) stepChoice(dx);
    },
    tick(dt, nowMs = 0) {
      if (!panel) return;
      const want = open ? 1 : 0;
      if (alpha !== want) {
        alpha = want > alpha ? Math.min(1, alpha + dt / FADE_S) : Math.max(0, alpha - dt / FADE_S);
        panel.setOpacity(alpha);
      }
      if (alpha > 0) panel.update(nowMs);
    },
    get isOpen() { return open; },
    get owner() { return owner; },
    get highlight() { return hi; },
    get alpha() { return alpha; },
    rows: () => (listW ? listW.props.items.slice() : []),
    /** The slider bars as drawn: [{ row, name, value, frac, hot }] (frac 0..1 along the bar; warm from BAR_WARM_FROM). */
    bars: () => (barsW ? barsW.props.key.map((b) => ({ ...b })) : []),
    panel: () => panel,
    dispose() {
      doClose();
      if (panel) { panel.dispose(); panel = null; }
      barsW = null;
      builtFor = -1; alpha = 0; hi = 0;
    },
  };
}
