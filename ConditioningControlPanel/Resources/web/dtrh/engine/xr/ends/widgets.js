/* ============================================================================
 * engine/xr/ends/widgets.js - two small additions to the kit's widgets for the
 * run's ends, in the kit's own widget shape (engine/xr/ui/widgets.js), so a
 * kit panel draws, hit-tests and presses them like its own:
 *
 *   pressPaint  a box that draws itself through a callback and can be pressed
 *               (a whole boon card on the fallback table, the recap card's
 *               plate that keeps a stray press off the game behind it);
 *   wrapLines   greedy word wrap for a caption the DOM lets wrap.
 *
 * Nothing here imports three.
 * ==========================================================================*/

/**
 * pressPaint({ x, y, w, h, visible?, key?, enabled?, draw(ctx, widget, state), onPress? })
 * `key` is any string or number that changes when the drawing should change; set() redraws only then.
 */
export function pressPaint({ x = 0, y = 0, w = 0, h = 0, visible = true, key = null, enabled = true, draw = null, onPress = null } = {}) {
  const widget = {
    kind: 'pressPaint', x, y, w, h, visible,
    props: { key, enabled, draw, onPress },
    state: { hover: false, pressed: false, hoverRow: -1, pressedRow: -1 },
    panel: null,
    get interactive() { return !!(widget.props.enabled && typeof widget.props.onPress === 'function'); },
    set(patch) {
      if (!patch) return false;
      let changed = false;
      for (const k of Object.keys(patch)) {
        const v = patch[k];
        if (k === 'x' || k === 'y' || k === 'w' || k === 'h' || k === 'visible') {
          if (widget[k] !== v) { widget[k] = v; changed = true; }
        } else if (widget.props[k] !== v) { widget.props[k] = v; changed = true; }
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
    draw(ctx) { if (widget.visible && typeof widget.props.draw === 'function') widget.props.draw(ctx, widget, widget.state); },
  };
  return widget;
}

/** Split text into at most maxLines lines no wider than maxW at the given font; the last line ends in an ellipsis
 *  when the text runs on. `font` is a CSS font string the context understands. */
export function wrapLines(ctx, text, font, maxW, maxLines = 3) {
  const words = String(text == null ? '' : text).split(/\s+/).filter(Boolean);
  if (!words.length) return [];
  ctx.font = font;
  const fits = (s) => ctx.measureText(s).width <= maxW;
  const lines = [];
  let cur = '';
  let i = 0;
  for (; i < words.length; i++) {
    const next = cur ? `${cur} ${words[i]}` : words[i];
    if (!cur || fits(next)) { cur = next; continue; }
    lines.push(cur);
    cur = words[i];
    if (lines.length === maxLines) break;
  }
  if (lines.length < maxLines && cur) { lines.push(cur); cur = ''; i = words.length; }
  if (i < words.length || cur) {
    let last = lines[lines.length - 1] || '';
    while (last.length > 1 && !fits(`${last}…`)) last = last.slice(0, -1);
    lines[lines.length - 1] = `${last}…`;
  }
  return lines;
}
