/* ============================================================================
 * engine/xr/ui/widgets.js - the kit's widgets: text, icon, bar, button, list,
 * plus paint (a widget that draws itself through a callback).
 *
 * A widget is a box in its panel's canvas pixels with a draw() and a set().
 * set() compares the new values with the old ones and asks the panel for a
 * redraw only when something visible changed, so a HUD can call set() every
 * frame and the canvas texture is re-uploaded only on a real change. Sizes
 * are text steps from theme.js (small, body, title, hero, banner, countdown).
 * ==========================================================================*/

import { textPx, COLORS, RADII, CSS_PX } from './theme.js';
import { plate, drawText, drawCover, drawContain, imageReady, roundRectPath, fontOf } from './draw.js';

const GEOMETRY = ['x', 'y', 'w', 'h', 'visible'];

function same(a, b) {
  if (a === b) return true;
  if (typeof a !== 'object' || typeof b !== 'object' || !a || !b) return false;
  if (Array.isArray(a) !== Array.isArray(b)) return false;
  if (Array.isArray(a)) return a.length === b.length && a.every((v, i) => same(v, b[i]));
  // a decoded image or any class instance is compared by identity only
  if (Object.getPrototypeOf(a) !== Object.prototype || Object.getPrototypeOf(b) !== Object.prototype) return false;
  const ka = Object.keys(a), kb = Object.keys(b);
  return ka.length === kb.length && ka.every((k) => same(a[k], b[k]));
}

function makeWidget(kind, { x = 0, y = 0, w = 0, h = 0, visible = true, ...props }, impl) {
  const widget = {
    kind, x, y, w, h, visible,
    props: { ...impl.defaults, ...props },
    state: { hover: false, pressed: false, hoverRow: -1, pressedRow: -1 },
    panel: null,
    get interactive() { return !!(impl.interactive && impl.interactive(widget.props)); },
    /** Change values; returns true (and asks the panel to redraw) only when one differs. */
    set(patch) {
      if (!patch) return false;
      let changed = false;
      for (const k of Object.keys(patch)) {
        let v = patch[k];
        if (impl.normalize) v = impl.normalize(k, v);
        if (GEOMETRY.includes(k)) {
          if (widget[k] !== v) { widget[k] = v; changed = true; }
        } else if (!same(widget.props[k], v)) {
          widget.props[k] = v; changed = true;
        }
      }
      if (changed && widget.panel) widget.panel.invalidate();
      return changed;
    },
    /** Panel-space hit: null on a miss, else { row } (row is -1 for widgets without rows). */
    hit(px, py) {
      if (!widget.visible) return null;
      if (px < widget.x || py < widget.y || px > widget.x + widget.w || py > widget.y + widget.h) return null;
      return impl.hitRow ? impl.hitRow(widget, py) : { row: -1 };
    },
    press(row) { if (impl.press) impl.press(widget, row); },
    draw(ctx) { if (widget.visible) impl.draw(ctx, widget, widget.props); },
  };
  if (impl.normalize) for (const k of Object.keys(widget.props)) widget.props[k] = impl.normalize(k, widget.props[k]);
  return widget;
}

/** One line of text, optionally on a chip (bg + ring + radius in CSS px). */
export function text(opts) {
  return makeWidget('text', opts, {
    defaults: { text: '', size: 'body', weight: 700, color: COLORS.hudText, align: 'left', glow: null, glowBlur: 0,
      alpha: 1, letterSpacing: 0, bg: null, ring: null, radius: RADII.chip, padX: 8 },
    draw(ctx, w, p) {
      if (p.bg || p.ring) plate(ctx, w.x, w.y, w.w, w.h, { radius: p.radius * CSS_PX, fill: p.bg, ring: p.ring });
      const pad = (p.bg || p.ring) ? p.padX * CSS_PX : 0;
      const tx = p.align === 'center' ? w.x + w.w / 2 : p.align === 'right' ? w.x + w.w - pad : w.x + pad;
      drawText(ctx, p.text, tx, w.y + w.h / 2, { px: textPx(p.size), weight: p.weight, color: p.color, align: p.align,
        glow: p.glow, glowBlur: p.glowBlur * CSS_PX, alpha: p.alpha, maxW: w.w - pad * 2, letterSpacing: p.letterSpacing });
    },
  });
}

/** An icon slot: a decoded image drawn cover-fit, or the glyph when there is no image (or it failed). */
export function icon(opts) {
  return makeWidget('icon', opts, {
    defaults: { glyph: '', image: null, size: 'title', radius: RADII.art, bg: null, ring: null, alpha: 1, filter: null,
      fit: 'cover' },
    draw(ctx, w, p) {
      if (p.bg || p.ring) plate(ctx, w.x, w.y, w.w, w.h, { radius: p.radius * CSS_PX, fill: p.bg, ring: p.ring });
      if (imageReady(p.image)) {
        ctx.save();
        ctx.globalAlpha = p.alpha;
        if (p.fit === 'contain') drawContain(ctx, p.image, w.x, w.y, w.w, w.h, p.radius * CSS_PX);
        else drawCover(ctx, p.image, w.x, w.y, w.w, w.h, p.radius * CSS_PX);
        ctx.restore();
        return;
      }
      if (!p.glyph) return;
      ctx.save();
      if (p.filter && 'filter' in ctx) ctx.filter = p.filter;
      drawText(ctx, p.glyph, w.x + w.w / 2, w.y + w.h / 2, { px: textPx(p.size), weight: 400, align: 'center',
        alpha: p.alpha, shadow: 'rgba(0, 0, 0, 0.55)' });
      ctx.restore();
    },
  });
}

/** A value bar (0..1), quantised to half a percent so a smoothly draining value redraws calmly. */
export function bar(opts) {
  return makeWidget('bar', opts, {
    defaults: { value: 0, fill: COLORS.focusFill, track: COLORS.barTrack, ring: COLORS.barRing, radius: RADII.bar, alpha: 1 },
    normalize(k, v) {
      if (k !== 'value') return v;
      const n = Number(v);
      return Number.isFinite(n) ? Math.round(Math.max(0, Math.min(1, n)) * 200) / 200 : 0;
    },
    draw(ctx, w, p) {
      ctx.save();
      ctx.globalAlpha = p.alpha;
      const r = p.radius * CSS_PX;
      plate(ctx, w.x, w.y, w.w, w.h, { radius: r, fill: p.track, ring: p.ring, ringWidth: 1 * CSS_PX });
      const fw = w.w * p.value;
      if (fw > 0.5) plate(ctx, w.x, w.y, Math.max(fw, Math.min(w.w, r * 2)), w.h, { radius: r, fill: p.fill });
      ctx.restore();
    },
  });
}

/**
 * A pill button in the .sf-btn look: hover lifts the ring to full pink, a press darkens it (no movement).
 * bg / ring / color / hoverBg / hoverRing / radius / weight override the .sf-btn tokens for a control that
 * wears another rule's look (the weather chip); dimDisabled false keeps a disabled one at full strength.
 */
export function button(opts) {
  return makeWidget('button', opts, {
    defaults: { label: '', size: 'body', enabled: true, primary: false, onPress: null, alpha: 1,
      bg: COLORS.btnBg, ring: COLORS.btnRing, color: COLORS.btnText, hoverBg: COLORS.btnHoverBg, hoverRing: COLORS.pink,
      radius: RADII.pill, weight: 600, dimDisabled: true },
    interactive: (p) => p.enabled && typeof p.onPress === 'function',
    press(w) { if (w.interactive) w.props.onPress(); },
    draw(ctx, w, p) {
      const { hover, pressed } = w.state;
      const on = w.interactive;
      const hot = on && (hover || pressed);
      const r = p.radius * CSS_PX;
      ctx.save();
      ctx.globalAlpha = p.alpha * (on || !p.dimDisabled ? 1 : 0.55);
      const fill = p.primary ? COLORS.btnPrimary : (hot ? p.hoverBg : p.bg);
      const ring = p.primary ? COLORS.btnPrimaryRing : (hot ? p.hoverRing : p.ring);
      plate(ctx, w.x, w.y, w.w, w.h, { radius: r, fill, ring });
      if (on && pressed) plate(ctx, w.x, w.y, w.w, w.h, { radius: r, fill: 'rgba(0, 0, 0, 0.18)' });
      drawText(ctx, p.label, w.x + w.w / 2, w.y + w.h / 2, { px: textPx(p.size), weight: p.weight, color: p.color,
        align: 'center', maxW: w.w - 20 * CSS_PX });
      ctx.restore();
    },
  });
}

/**
 * A list of rows: items = [{ key?, glyph?, text, sub?, color?, alpha?, ring?, bg? }]. With onPick the
 * rows are buttons (hover and pressed rows tint); without it the list is a display (toasts, the toy dock).
 */
export function list(opts) {
  return makeWidget('list', opts, {
    defaults: { items: [], rowH: 0, gap: 4, size: 'body', subSize: 'small', onPick: null, color: COLORS.hudText,
      rowBg: null, rowRing: null, radius: RADII.card },
    interactive: (p) => typeof p.onPick === 'function',
    hitRow(w, py) {
      const p = w.props;
      const step = rowH(w) + p.gap * CSS_PX;
      const i = Math.floor((py - w.y) / step);
      return i >= 0 && i < p.items.length && py - w.y - i * step <= rowH(w) ? { row: i } : { row: -1 };
    },
    press(w, row) {
      const p = w.props;
      if (typeof p.onPick === 'function' && row >= 0 && row < p.items.length) p.onPick(row, p.items[row]);
    },
    draw(ctx, w, p) {
      const rh = rowH(w);
      const step = rh + p.gap * CSS_PX;
      const glyphW = textPx(p.size) * 1.5;
      const maxRows = Math.max(0, Math.floor((w.h + p.gap * CSS_PX) / step));
      p.items.slice(0, maxRows).forEach((it, i) => {
        const y = w.y + i * step;
        const alpha = it.alpha == null ? 1 : it.alpha;
        if (alpha <= 0) return;
        ctx.save();
        ctx.globalAlpha = alpha;
        const hot = typeof p.onPick === 'function' && (w.state.hoverRow === i || w.state.pressedRow === i);
        const bg = it.bg || p.rowBg;
        const ring = hot ? COLORS.pink : (it.ring || p.rowRing);
        if (bg || ring) plate(ctx, w.x, y, w.w, rh, { radius: p.radius * CSS_PX, fill: hot ? COLORS.btnHoverBg : bg, ring });
        ctx.restore();
        const pad = (bg || ring) ? 10 * CSS_PX : 0;
        let tx = w.x + pad;
        if (it.glyph) {
          drawText(ctx, it.glyph, tx + glyphW / 2, y + rh / 2, { px: textPx(p.size), weight: 400, align: 'center', alpha });
          tx += glyphW + 4 * CSS_PX;
        }
        const color = it.color || p.color;
        const maxW = w.x + w.w - pad - tx;
        if (it.sub) {
          drawText(ctx, it.text, tx, y + rh * 0.36, { px: textPx(p.size), color, alpha, maxW });
          drawText(ctx, it.sub, tx, y + rh * 0.74, { px: textPx(p.subSize), weight: 600, color, alpha: alpha * 0.8, maxW });
        } else {
          drawText(ctx, it.text, tx, y + rh / 2, { px: textPx(p.size), color, alpha, maxW });
        }
      });
    },
  });
}
function rowH(w) {
  const p = w.props;
  if (p.rowH > 0) return p.rowH;
  const t = textPx(p.size);
  return Math.round(t * 1.45 + (p.items.some((i) => i && i.sub) ? textPx(p.subSize) * 1.1 : 0));
}

/** A widget that draws itself: key is compared like any value, draw(ctx, widget) paints the box. */
export function paint(opts) {
  return makeWidget('paint', opts, {
    defaults: { key: null, draw: null },
    draw(ctx, w, p) { if (typeof p.draw === 'function') p.draw(ctx, w); },
  });
}

// re-exported for HUD code that paints a custom widget in the same idiom
export { plate, drawText, roundRectPath, fontOf };
