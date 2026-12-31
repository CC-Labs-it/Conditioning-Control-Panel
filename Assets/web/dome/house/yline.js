/* ============================================================================
 * dome/house/yline.js - how the house puts the Y line on its panels (lane
 * HOUSE).
 *
 * The Y line ("Y options and exit": a round yellow Y key and bold yellow
 * words) is the help lane's (dome/house/help/, its yLine helper). The house
 * asks for it through yLineFor(help): the help lane's own helper when its
 * module exports one, else a stand-in drawn the mockup's way, so the house's
 * panels carry the line while the help lane is not in the tree. A press on the
 * stand-in calls onPress (the house hands the help api's way to open the
 * options, when there is one).
 *
 *   const draw = yLineFor({ kit, helpModule, help, onPress });
 *   draw(panel, x, y, w, h)   adds the line to a kit panel, centred in the box; returns { widget, h }
 * ==========================================================================*/

import { COPY } from './contract.js';

export const Y_LOOK = Object.freeze({ yellow: '#ffe14d', glow: 'rgba(255, 225, 77, 0.45)', keyInk: '#1a1206', bar: 'rgba(255, 225, 77, 0.35)' });

/** The stand-in: one kit button with no plate, its art painted over it (the round Y key, then COPY.yLine). */
export function standInYLine(kit, onPress) {
  const { button, paint, textPx, CSS_PX, drawText, fontOf } = kit;
  return (panel, x, y, w, h) => {
    const px = Math.round(textPx('body') * 0.95), key = Math.round(h * 0.86);
    const clear = 'rgba(0, 0, 0, 0)';
    const b = panel.add(button({ x, y, w, h, label: '', radius: 999, bg: clear, ring: clear, hoverBg: clear, hoverRing: clear,
      onPress: () => { if (typeof onPress === 'function') onPress(); } }));
    const art = panel.add(paint({ x, y: y - 14, w, h: h + 14, key: 'yline', draw: (c) => {
      c.save();
      c.strokeStyle = Y_LOOK.bar; c.lineWidth = 1.2 * CSS_PX;
      c.beginPath(); c.moveTo(x + w * 0.1, y - 8); c.lineTo(x + w * 0.9, y - 8); c.stroke();
      c.font = fontOf(px, 800);
      const tw = c.measureText(COPY.yLine).width;
      const total = key + 22 + tw;
      const x0 = x + (w - total) / 2, cy = y + h / 2 + 4;
      c.shadowColor = 'rgba(255, 225, 77, 0.7)'; c.shadowBlur = b.state.hover ? 34 : 22;
      c.fillStyle = Y_LOOK.yellow;
      c.beginPath(); c.arc(x0 + key / 2, cy, key / 2, 0, Math.PI * 2); c.fill();
      c.restore();
      drawText(c, 'Y', x0 + key / 2, cy, { px: Math.round(key * 0.62), weight: 900, color: Y_LOOK.keyInk, align: 'center', shadow: null });
      drawText(c, COPY.yLine, x0 + key + 22, cy, { px, weight: 800, color: Y_LOOK.yellow, glow: Y_LOOK.glow, glowBlur: 14 });
    } }));
    art.hit = () => null;
    return { widget: b, h };
  };
}

/**
 * The house's way to draw the Y line: the help module's yLine when it has one (called as yLine({ kit, panel, x, y, w,
 * h, onPress }), the shape asked for in the house's log; a positional (panel, x, y, w, h) helper works too), else the
 * stand-in. Never throws: a helper that throws leaves the stand-in's line.
 */
export function yLineFor({ kit, helpModule = null, onPress = null } = {}) {
  const stand = standInYLine(kit, onPress);
  const theirs = helpModule && typeof helpModule.yLine === 'function' ? helpModule.yLine : null;
  if (!theirs) return stand;
  return (panel, x, y, w, h) => {
    try {
      const r = theirs.length >= 2 ? theirs(panel, x, y, w, h, { kit, onPress }) : theirs({ kit, panel, x, y, w, h, onPress });
      if (r) return r.widget ? r : { widget: r, h };
    } catch (e) { /* the stand-in below */ }
    return stand(panel, x, y, w, h);
  };
}
