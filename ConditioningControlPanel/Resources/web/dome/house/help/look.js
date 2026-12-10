/* ============================================================================
 * dome/house/help/look.js - the look of lane HELP's panels and the Y line that
 * every panel of the house carries (owner 2026-12-10: "press Y to open the
 * option menu, and eventually Exit - in any mode ... bold and different color,
 * in any option screen we pop up, so its impossible to miss").
 *
 * The colours are the approved mockup's (C:/wt-vr-kit/dome/mockup-doors):
 * the navy panel with the pink edge, the monospace verb chips, the pink got it
 * pill, and the Y line: a round yellow key with a dark Y on it and the words
 * of COPY.yLine in bold yellow beside it, under a thin yellow rule when it
 * closes a panel (the mockup's .ybar).
 *
 * Both lanes draw the Y line through this file, so it looks the same on every
 * panel:
 *
 *   drawYLine(ctx, cx, cy, { px, align, alpha, hot })   paint it at (cx, cy) (cy is its middle)
 *   measureYLine(ctx, { px })                           -> { w, h } of the key and the words
 *   yLine({ kit, x, y, w, h, onPress, px, bar })        a kit widget to panel.add(): the Y line
 *                                                       centred in its box (with the rule on top
 *                                                       when bar is true); with onPress it takes
 *                                                       the ray and the mouse like a button and
 *                                                       opens the options menu
 *   yLineHeight(kit, { bar, px })                       the box height the widget wants (h defaults to it)
 *   yLine({ kit, panel, x, y, w, onPress })             handed a panel: adds the line to it and answers
 *                                                       { widget, h } (lane HOUSE's shape)
 *
 * No three.js here: node tests draw it into a stub canvas.
 * ==========================================================================*/

import { COPY } from '../contract.js';
import { fontStr, measure, MONO } from '../../../dtrh/engine/xr/warren/index.js';
import { device, INK } from './device.js';
import { drawGlyph } from './glyphs.js';

export { MONO };

export const HELP_LOOK = Object.freeze({
  panelBg: 'rgba(24, 17, 44, 0.94)',       // the mockup's --panel
  edge: '#e2589e',                         // --edge
  edgeGlow: 'rgba(226, 88, 158, 0.38)',
  title: '#ffffff',
  titleGlow: 'rgba(255, 111, 181, 0.6)',
  text: '#ffffff',
  sub: '#cdbcd9',
  lede: '#ffd6ea',
  verbText: '#ffb3d9',
  verbRing: '#d0559a',
  verbBg: 'rgba(120, 40, 90, 0.35)',
  got: Object.freeze(['#c94fa6', '#9a3f9d']),
  gotRing: '#f08ac6',
  rowRing: 'rgba(226, 88, 158, 0.6)',
  rowHot: '#a77bff',                       // --vio, the focus colour
  rowHotGlow: 'rgba(167, 123, 255, 0.55)',
  rowHotFill: 'rgba(70, 44, 110, 0.55)',
  yellow: INK.options,
  yellowGlow: 'rgba(255, 225, 77, 0.55)',
  keyInk: '#1a1206',
  ybarRule: 'rgba(255, 225, 77, 0.4)',
  pillBg: 'rgba(10, 6, 18, 0.82)',
  pillRing: '#3a2b52',
  pillText: '#ffffff',
});

/** The Y line's words are a size between the body and the title, so they read first on every panel. */
export const Y_DEG = 1.7;
/** The Y lines on the house's panels, redrawn when the player's device changes (lane ONBOARD: the key shows the letter
 * the held controller prints, or three bars when the device has no such letter). */
const lines = new Set();
export function refreshYLines() { for (const wd of lines) { if (wd.panel) wd.panel.invalidate(); else lines.delete(wd); } }

const textPxOf = (kit, deg) => (kit && typeof kit.textPx === 'function' ? kit.textPx(deg) : Math.round(deg * 48));
const cssOf = (kit) => (kit && kit.CSS_PX) || 3.5;

/** The parts of the line at px: the key's diameter, the gap, the words' width. */
function parts(ctx, px) {
  const d = Math.round(px * 1.45);
  const gap = Math.round(px * 0.5);
  const tw = measure(ctx, COPY.yLine, fontStr(px, 800, false));
  return { d, gap, tw, w: d + gap + tw, h: d };
}

export function measureYLine(ctx, { px = 82 } = {}) {
  const p = parts(ctx, px);
  return { w: p.w, h: p.h };
}

/**
 * Paint the Y line with its middle at cy. align 'center' centres the whole line on cx, 'left' starts it at cx,
 * 'right' ends it there. hot (a ray or the mouse on it) brightens the glow.
 */
export function drawYLine(ctx, cx, cy, { px = 82, align = 'center', alpha = 1, hot = false } = {}) {
  const p = parts(ctx, px);
  const x0 = align === 'left' ? cx : align === 'right' ? cx - p.w : cx - p.w / 2;
  const r = p.d / 2;
  ctx.save();
  ctx.globalAlpha = alpha;
  drawGlyph(ctx, { name: 'key', key: device().key }, x0, cy - r, p.d, HELP_LOOK.yellow, { hot });   // the round key, glowing
  // the words, bold yellow with a soft yellow glow
  ctx.textBaseline = 'middle';
  ctx.textAlign = 'left';
  ctx.font = fontStr(px, 800, false);
  ctx.fillStyle = HELP_LOOK.yellow;
  ctx.shadowColor = HELP_LOOK.yellowGlow;
  ctx.shadowBlur = px * (hot ? 0.5 : 0.3);
  ctx.fillText(COPY.yLine, x0 + p.d + p.gap, cy);
  ctx.shadowColor = 'rgba(0, 0, 0, 0.7)';
  ctx.shadowBlur = px * 0.06;
  ctx.shadowOffsetY = px * 0.03;
  ctx.fillText(COPY.yLine, x0 + p.d + p.gap, cy);
  ctx.restore();
  return { x: x0, w: p.w, h: p.h };
}

/** The height a yLine widget wants: the key with air round it, and the rule's band when bar is true. */
export function yLineHeight(kit, { bar = false, px = textPxOf(kit, Y_DEG) } = {}) {
  const line = Math.round(px * 1.45 + px * 0.5);
  return bar ? line + Math.round(px * 0.55) : line;
}

/**
 * The Y line as a kit widget: { x, y, w, h } in its panel's canvas pixels. With onPress it is interactive (the ray's
 * trigger or the flat page's mouse presses it), without it it is a picture only. bar: the thin yellow rule across
 * the top of the box, the mockup's .ybar, for the line that closes a panel. Built on the kit's own button widget so
 * the panel's ray routing treats it like any button; only its drawing is the Y line's.
 */
export function yLine({ kit, panel = null, x = 0, y = 0, w = 0, h = 0, onPress = null, px = textPxOf(kit, Y_DEG), bar = false, align = 'center', visible = true } = {}) {
  const css = cssOf(kit);
  if (!(h > 0)) h = yLineHeight(kit, { bar, px });
  const wd = kit.button({ x, y, w, h, visible, label: '', onPress: typeof onPress === 'function' ? onPress : null, dimDisabled: false });
  wd.kind = 'yline';
  lines.add(wd);
  wd.draw = (ctx) => {
    if (!wd.visible) return;
    const hot = wd.interactive && (wd.state.hover || wd.state.pressed);
    let cy = wd.y + wd.h / 2;
    if (bar) {
      const band = Math.round(px * 0.55);
      ctx.save();
      ctx.fillStyle = HELP_LOOK.ybarRule;
      ctx.fillRect(wd.x, wd.y, wd.w, Math.max(1, Math.round(1 * css)));
      ctx.restore();
      cy = wd.y + band + (wd.h - band) / 2;
    }
    const cx = align === 'left' ? wd.x : align === 'right' ? wd.x + wd.w : wd.x + wd.w / 2;
    drawYLine(ctx, cx, cy, { px, align, hot });
  };
  // lane HOUSE's shape: handed a panel, the line is added to it and the answer is { widget, h }
  if (panel && typeof panel.add === 'function') { panel.add(wd); return { widget: wd, h }; }
  return wd;
}
