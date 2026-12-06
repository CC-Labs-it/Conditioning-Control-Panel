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

/**
 * createPicker({ THREE, xr, kit, switches, createCanvas? })
 * kit = engine/xr/ui exports; switches = engine/xr/switches.js exports.
 * Returns { open(hand), close(), toggle(hand), stick(hand, x, y, dt), tick(dt, nowMs), get isOpen,
 *   get owner, get highlight, rows(), dispose(), panel() }.
 */
export function createPicker({ THREE, xr, kit, switches, createCanvas } = {}) {
  let panel = null, title = null, listW = null, hint = null, builtFor = -1;
  let open = false, owner = null, hi = 0, alpha = 0, removeRay = null;
  const offs = [];
  const stepX = createStepper({ delay: 0.45, repeat: 0.35 });
  const stepY = createStepper({ delay: 0.45, repeat: 0.3 });

  const opts = () => { try { return switches.listOptions(); } catch (e) { return []; } };

  function build(n) {
    if (panel) { panel.dispose(); panel = null; }
    const { textPx, COLORS } = kit;
    const rowH = Math.round(textPx('body') * 1.45 + textPx('small') * 1.1);
    const gap = 10;
    const titleH = Math.round(textPx('title') * 1.4);
    const hintH = Math.round(textPx('small') * 1.5);
    const rows = Math.max(1, n);
    const H = PAD + titleH + rows * (rowH + gap) + hintH * 2 + PAD;
    panel = kit.createPanel({ THREE, width: W_PX, height: H, name: 'xr-picker', background: 'card', overlay: true,
      renderOrder: 40, createCanvas });   // over every HUD and voice card (20 to 31): the owner called it up
    title = panel.add(kit.text({ x: PAD, y: PAD, w: W_PX - PAD * 2, h: titleH, text: 'options', size: 'title',
      color: COLORS.hudText, align: 'center' }));
    listW = panel.add(kit.list({ x: PAD, y: PAD + titleH, w: W_PX - PAD * 2, h: rows * (rowH + gap), items: [], rowH, gap: gap / kit.CSS_PX,
      rowBg: 'rgba(255, 255, 255, 0.04)', onPick: (row) => { hi = row; stepChoice(1); } }));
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
    const list = opts();
    if (!list.length) {
      listW.set({ items: [{ text: 'nothing to choose yet', sub: 'no option is registered in this build', alpha: 0.7 }] });
      return;
    }
    hi = Math.max(0, Math.min(list.length - 1, hi));
    listW.set({ items: list.map((o, i) => {
      const k = o.choices.indexOf(o.value);
      const pos = `${k + 1} of ${o.choices.length}`;
      return i === hi
        ? { text: o.name, sub: `‹  ${o.value}  ›     ${pos}`, ring: kit.COLORS.pink, bg: kit.COLORS.btnHoverBg }
        : { text: o.name, sub: `${o.value}     ${pos}`, alpha: 0.8 };
    }) });
  }

  function stepChoice(dir) {
    const list = opts();
    const o = list[hi];
    if (!o) return null;
    const v = switches.cycleOption(o.name, dir);
    refresh();
    return v;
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
  }
  function unsubscribe() { while (offs.length) { const f = offs.pop(); try { f(); } catch (e) { /* ignore */ } } }

  function doOpen(hand) {
    const n = opts().length;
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
    /** The owning hand's stick while open: y moves the highlight (forward = up), x steps the choice. */
    stick(hand, x, y, dt) {
      if (!open || (owner && hand && hand !== owner)) return;
      const n = opts().length;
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
    panel: () => panel,
    dispose() {
      doClose();
      if (panel) { panel.dispose(); panel = null; }
      builtFor = -1; alpha = 0; hi = 0;
    },
  };
}
