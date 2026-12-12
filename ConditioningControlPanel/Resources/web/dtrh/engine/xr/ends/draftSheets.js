/* ============================================================================
 * engine/xr/ends/draftSheets.js - the boon draft's flat parts in the world
 * (game/xrEnds.js). The cards themselves are already 3D (engine/boonPick.js,
 * the junction doors of a draft room) and already take the ray; these are the
 * words and buttons the DOM lays over them.
 *
 *   createChromeSheet  the caption, reroll and resist of the in-tube draft and
 *                      of a draft room (.cf-boonpick: boonPick.js and
 *                      chaosRun.js build the same three controls);
 *   createTableSheet   the old DOM draft table (overlays.showDraft), which the
 *                      game shows only when no 3D cards were attached.
 *
 * Both are kit panels; a press calls the function the caller hands in, which
 * clicks the DOM control itself, so the module's own listener runs.
 * ==========================================================================*/

import { CHROME, TABLE } from './looks.js';
import { pressPaint, wrapLines } from './widgets.js';

const inert = (widget) => { if (!widget.interactive) widget.hit = () => null; return widget; };

/**
 * createChromeSheet({ THREE, kit, createCanvas?, onReroll, onResist })
 * set({ caption, reroll: { label, shown, enabled }, resist: { label, shown } }) changes what it shows.
 */
export function createChromeSheet({ THREE, kit, createCanvas, onReroll, onResist, renderOrder = 24 }) {
  const { createPanel, button, textPx, CSS_PX, fontOf } = kit;
  const px = (css) => Math.round(css * CSS_PX);
  const W = px(CHROME.widthCss);
  const capPx = textPx(CHROME.capDeg);
  const capLineH = Math.round(capPx * 1.4);
  const capPadY = px(8), capPadX = px(16);
  const capH = capPadY * 2 + capLineH * CHROME.capLines;
  const btnH = Math.round(textPx('body') * 1.45) + px(14);
  const gapY = px(14);
  const H = capH + gapY + btnH;
  const panel = createPanel({ THREE, width: W, height: H, name: 'xr-ends-chrome', background: null, maxHz: 20, createCanvas, renderOrder });

  let caption = '';
  const cap = panel.add(inert(pressPaint({ x: 0, y: 0, w: W, h: capH, key: '',
    draw: (ctx, b) => {
      if (!caption) return;
      const font = fontOf(capPx, 400);
      const lines = wrapLines(ctx, caption, font, b.w - capPadX * 2, CHROME.capLines);
      const used = capPadY * 2 + capLineH * lines.length;
      const top = b.y + b.h - used;   // the caption sits right above the buttons, however many lines it takes
      kit.plate(ctx, b.x, top, b.w, used, { radius: CHROME.capRadiusCss * CSS_PX, fill: CHROME.capBg, ring: CHROME.capRing });
      lines.forEach((ln, i) => kit.drawText(ctx, ln, b.x + b.w / 2, top + capPadY + capLineH * (i + 0.5),
        { px: capPx, weight: 400, color: CHROME.capColor, align: 'center' }));
    } })));
  const bw = px(CHROME.buttonWCss), gap = px(CHROME.buttonGapCss);
  const reroll = panel.add(button({ x: 0, y: capH + gapY, w: bw, h: btnH, label: '', visible: false,
    onPress: () => { if (onReroll) onReroll(); } }));
  const resist = panel.add(button({ x: 0, y: capH + gapY, w: bw, h: btnH, label: '', visible: false,
    onPress: () => { if (onResist) onResist(); } }));

  function set({ caption: c = '', reroll: rr = null, resist: rs = null } = {}) {
    if (c !== caption) { caption = c; cap.set({ key: c }); }
    const showR = !!(rr && rr.shown), showS = !!(rs && rs.shown);
    const n = (showR ? 1 : 0) + (showS ? 1 : 0);
    let x = (W - (n * bw + (n - 1) * gap)) / 2;
    reroll.set({ visible: showR, label: rr ? rr.label : '', enabled: !!(rr && rr.enabled !== false), x });
    if (showR) x += bw + gap;
    resist.set({ visible: showS, label: rs ? rs.label : '', enabled: true, x });
  }

  return { panel, widgets: { cap, reroll, resist }, set, update: (t) => panel.update(t), dispose: () => panel.dispose() };
}

/**
 * createTableSheet({ THREE, kit, view, createCanvas?, loadImage?, resolveUrl? })
 * view = the seam's 'draft' data { title, options:[{ id, curse, duo, rarity, art, name, desc, flavor, tag, press }],
 * reroll, resist, auto }. setView(view) refreshes it (same option count; a different count needs a new sheet).
 */
export function createTableSheet({ THREE, kit, view, createCanvas, loadImage = null, resolveUrl = (u) => u, renderOrder = 24 }) {
  const { createPanel, text, button, textPx, CSS_PX, fontOf } = kit;
  const px = (css) => Math.round(css * CSS_PX);
  const lineH = (deg) => Math.round(textPx(deg) * 1.4);
  const W = px(TABLE.widthCss);
  const PAD = px(18);
  const art = px(TABLE.artCss);
  const rowPad = px(12);
  const rowH = Math.max(art + rowPad * 2, rowPad * 2 + lineH(TABLE.nameDeg) + lineH(TABLE.descDeg) * TABLE.descLines + lineH(TABLE.flavorDeg));
  const rowGap = px(10);
  const titleH = lineH(TABLE.titleDeg) + px(10);
  const btnH = Math.round(textPx('body') * 1.45) + px(14);
  const autoH = lineH(TABLE.autoDeg);
  const count = (view && view.options ? view.options.length : 0);
  const H = PAD + titleH + count * (rowH + rowGap) + px(8) + btnH + px(10) + autoH + PAD;
  const panel = createPanel({ THREE, width: W, height: H, name: 'xr-ends-table', background: null, maxHz: 20, createCanvas, renderOrder });

  // the plate keeps a press that misses every control off the game behind the sheet
  panel.add(pressPaint({ x: 0, y: 0, w: W, h: H, key: 'plate',
    draw: (ctx, b) => kit.plate(ctx, b.x, b.y, b.w, b.h, { radius: 16 * CSS_PX, fill: TABLE.bg, ring: TABLE.ring }), onPress: () => {} }));
  const title = panel.add(inert(text({ x: PAD, y: PAD, w: W - PAD * 2, h: lineH(TABLE.titleDeg), text: '', size: TABLE.titleDeg,
    weight: 700, align: 'center', color: TABLE.text, glow: TABLE.titleGlow, glowBlur: 18, letterSpacing: 0.12 })));

  let current = view;
  const images = new Map();   // art url -> decoded image (or null while loading / failed)
  let gen = 0;
  const rows = [];
  for (let i = 0; i < count; i++) {
    const y = PAD + titleH + i * (rowH + rowGap);
    const row = panel.add(pressPaint({ x: PAD, y, w: W - PAD * 2, h: rowH, key: '',
      draw: (ctx, b, st) => drawOption(ctx, b, st, current && current.options[i]),
      onPress: () => { const o = current && current.options[i]; if (o && o.press) o.press(); } }));
    rows.push(row);
  }
  const by = PAD + titleH + count * (rowH + rowGap) + px(8);
  const bw = px(200), gap = px(12);
  const reroll = panel.add(button({ x: 0, y: by, w: bw, h: btnH, label: '', visible: false,
    onPress: () => { if (current && current.reroll && current.reroll.press) current.reroll.press(); } }));
  const resist = panel.add(button({ x: 0, y: by, w: bw, h: btnH, label: '', visible: false,
    onPress: () => { if (current && current.resist && current.resist.press) current.resist.press(); } }));
  const auto = panel.add(inert(text({ x: PAD, y: by + btnH + px(10), w: W - PAD * 2, h: autoH, text: '', size: TABLE.autoDeg,
    weight: 400, align: 'center', color: TABLE.text, alpha: 0.65 })));

  function lookOf(o) {
    if (o.curse) return { bg: TABLE.sin.bg, ring: TABLE.sin.ring, color: TABLE.sin.color };
    const ring = o.duo ? TABLE.rings.duo : (TABLE.rings[o.rarity] || TABLE.boon.ring);
    return { bg: TABLE.boon.bg, ring, color: TABLE.boon.color };
  }

  function drawOption(ctx, b, st, o) {
    if (!o) return;
    const look = lookOf(o);
    const hot = st && (st.hover || st.pressed);
    kit.plate(ctx, b.x, b.y, b.w, b.h, { radius: TABLE.radiusCss * CSS_PX, fill: look.bg, ring: hot ? kit.COLORS.pink : look.ring });
    const img = images.get(o.art);
    const ax = b.x + rowPad, ay = b.y + (b.h - art) / 2;
    if (img && kit.imageReady(img)) {
      ctx.save(); ctx.globalAlpha = 0.95; kit.drawCover(ctx, img, ax, ay, art, art, 9 * CSS_PX); ctx.restore();
    } else {
      kit.drawText(ctx, o.curse ? '☠' : '◈', ax + art / 2, ay + art / 2, { px: textPx('title'), weight: 400, color: look.color, align: 'center' });
    }
    const tx = ax + art + rowPad;
    const tw = b.x + b.w - rowPad - tx;
    let ty = b.y + rowPad;
    kit.drawText(ctx, o.name, tx, ty + lineH(TABLE.nameDeg) / 2, { px: textPx(TABLE.nameDeg), weight: 800, color: look.color, maxW: tw });
    ty += lineH(TABLE.nameDeg);
    const descFont = fontOf(textPx(TABLE.descDeg), 400);
    for (const ln of wrapLines(ctx, o.desc, descFont, tw, TABLE.descLines)) {
      kit.drawText(ctx, ln, tx, ty + lineH(TABLE.descDeg) / 2, { px: textPx(TABLE.descDeg), weight: 400, color: look.color, alpha: 0.92, maxW: tw });
      ty += lineH(TABLE.descDeg);
    }
    if (o.flavor) {
      kit.drawText(ctx, o.flavor, tx, ty + lineH(TABLE.flavorDeg) / 2, { px: textPx(TABLE.flavorDeg), weight: 400, color: look.color,
        alpha: 0.55, maxW: tw * 0.75 });
    }
    kit.drawText(ctx, o.tag, b.x + b.w - rowPad, b.y + b.h - rowPad - lineH(TABLE.tagDeg) / 2, { px: textPx(TABLE.tagDeg), weight: 400,
      color: look.color, alpha: 0.6, align: 'right' });
  }

  function keyOf(o, i) {
    if (!o) return '';
    const img = images.get(o.art);
    return [o.id, o.name, o.desc, o.flavor, o.tag, o.curse, o.duo, o.rarity, img ? 1 : 0, i].join('|');
  }

  function fetchArt(o) {
    if (!o || !o.art || images.has(o.art) || typeof loadImage !== 'function') return;
    images.set(o.art, null);
    const mine = gen;
    try {
      loadImage(resolveUrl(o.art), (img) => {
        if (mine !== gen) return;
        images.set(o.art, img || null);
        refresh();
      });
    } catch (e) { /* the glyph stands in */ }
  }

  function refresh() {
    if (!current) return;
    title.set({ text: current.title || '' });
    rows.forEach((r, i) => r.set({ key: keyOf(current.options[i], i) }));
    const showR = !!current.reroll, showS = !!current.resist;
    const n = (showR ? 1 : 0) + (showS ? 1 : 0);
    let x = (W - (n * bw + Math.max(0, n - 1) * gap)) / 2;
    reroll.set({ visible: showR, x, label: showR ? current.reroll.label : '', enabled: !!(showR && current.reroll.enabled !== false) });
    if (showR) x += bw + gap;
    resist.set({ visible: showS, x, label: showS ? current.resist.label : '' });
    auto.set({ text: current.auto || '' });
  }

  function setView(v) {
    current = v;
    if (v && v.options) for (const o of v.options) fetchArt(o);
    refresh();
  }
  setView(view);

  return {
    panel, get count() { return count; }, widgets: { title, rows, reroll, resist, auto },
    setView, update: (t) => panel.update(t),
    dispose() { gen++; images.clear(); panel.dispose(); },
  };
}
