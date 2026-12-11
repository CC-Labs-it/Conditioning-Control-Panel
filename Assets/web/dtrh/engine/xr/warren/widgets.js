/* ============================================================================
 * engine/xr/warren/widgets.js - the two Warren controls the kit's pill button
 * cannot draw, and the row layout the FALL IN setup uses.
 *
 * glowButton: the FALL IN caption and its drop-in hint are glowing text with
 * no plate (.wr-fall-cap--btn, .wr-fall-hint); on hover the glow deepens and a
 * faint pill shows where the press will land (the DOM grows the caption by 6 %
 * instead, which a world panel does not do: nothing here scales). It has the
 * kit widget's shape (x, y, w, h, visible, props, state, set, hit, press, draw),
 * so a kit panel hosts it, hit-tests it and tracks its hover and press.
 *
 * rowLayout: centred rows of measured widths that wrap like the DOM's
 * flex-wrap pill rows (.wr-pills--center).
 * ==========================================================================*/

import { textPx, CSS_PX } from '../ui/theme.js';
import { plate } from '../ui/draw.js';
import { drawLine } from './text.js';

/** A press-able line of glowing text (kit widget shape). */
export function glowButton({ x = 0, y = 0, w = 0, h = 0, visible = true, ...props } = {}) {
  const widget = {
    kind: 'glowButton', x, y, w, h, visible,
    props: { label: '', size: 'body', weight: 800, color: '#fff', hoverColor: null, glow: null, glowBlur: 22,
      hoverGlow: null, hoverBg: null, hoverRing: null, radius: 12, letterSpacing: 0, alpha: 1, enabled: true,
      onPress: null, ...props },
    state: { hover: false, pressed: false, hoverRow: -1, pressedRow: -1 },
    panel: null,
    get interactive() { return !!(widget.props.enabled && typeof widget.props.onPress === 'function'); },
    set(patch) {
      if (!patch) return false;
      let changed = false;
      for (const k of Object.keys(patch)) {
        if (['x', 'y', 'w', 'h', 'visible'].includes(k)) {
          if (widget[k] !== patch[k]) { widget[k] = patch[k]; changed = true; }
        } else if (widget.props[k] !== patch[k]) { widget.props[k] = patch[k]; changed = true; }
      }
      if (changed && widget.panel) widget.panel.invalidate();
      return changed;
    },
    hit(px, py) {
      if (!widget.visible) return null;
      if (px < widget.x || py < widget.y || px > widget.x + widget.w || py > widget.y + widget.h) return null;
      return { row: -1 };
    },
    press() { if (widget.interactive) widget.props.onPress(); },
    draw(ctx) {
      if (!widget.visible) return;
      const p = widget.props;
      const hot = widget.interactive && (widget.state.hover || widget.state.pressed);
      if (hot && (p.hoverBg || p.hoverRing)) {
        plate(ctx, widget.x, widget.y, widget.w, widget.h, { radius: p.radius * CSS_PX, fill: p.hoverBg, ring: p.hoverRing });
      }
      if (widget.interactive && widget.state.pressed) {
        plate(ctx, widget.x, widget.y, widget.w, widget.h, { radius: p.radius * CSS_PX, fill: 'rgba(0, 0, 0, 0.18)' });
      }
      drawLine(ctx, p.label, widget.x + widget.w / 2, widget.y + widget.h / 2, {
        px: textPx(p.size), weight: p.weight, color: hot && p.hoverColor ? p.hoverColor : p.color, align: 'center',
        maxW: widget.w - 12 * CSS_PX, alpha: p.alpha, glow: hot && p.hoverGlow ? p.hoverGlow : p.glow,
        glowBlur: (p.glowBlur || 0) * CSS_PX * (hot ? 1.25 : 1), letterSpacing: p.letterSpacing,
      });
    },
  };
  return widget;
}

/**
 * Lay out items of the given widths in centred rows inside maxW, wrapping like flex-wrap.
 * Returns [{ x, row }] per item (x relative to the row box's left edge) and the row count.
 */
export function rowLayout(widths, maxW, gap) {
  const rows = [];
  let cur = [];
  let curW = 0;
  widths.forEach((w, i) => {
    const need = cur.length ? curW + gap + w : w;
    if (cur.length && need > maxW) { rows.push({ items: cur, w: curW }); cur = []; curW = 0; }
    curW = cur.length ? curW + gap + w : w;
    cur.push(i);
  });
  if (cur.length) rows.push({ items: cur, w: curW });
  const out = new Array(widths.length);
  rows.forEach((r, ri) => {
    let x = (maxW - r.w) / 2;
    for (const i of r.items) { out[i] = { x: Math.round(x), row: ri }; x += widths[i] + gap; }
  });
  return { places: out, rows: rows.length };
}
