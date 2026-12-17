/* ============================================================================
 * dome/house/help/options.js - the options menu Y opens, from every place of
 * the house, a card included (owner 2026-12-10: "press Y to open the option
 * menu, and eventually Exit - in any mode").
 *
 * The rows, in the mockup's order: close the options menu, show the help card
 * again, back to the doors, exit the hypnodrome. The exit row wears the bold
 * yellow of the Y line, so the way out is the one thing on the panel that
 * cannot be missed. In Drift one more row, before back to the doors, opens
 * the dome's own A menu (sound, depth dial, tilt); its words are not in COPY
 * yet (the director picks them with the owner), so that row is only built
 * when it is handed its words. The foot line says Y closes the menu again.
 *
 *   optionRows(where, { menuWords })   -> [{ key, label, exit? }] (pure)
 *   buildOptionsPanel({ THREE, kit, rows, onPick, createCanvas })
 *                                      -> { panel, layout, rows: [widget] }
 * ==========================================================================*/

import { COPY } from '../contract.js';
import { fontStr, wrapRuns } from '../../../dtrh/engine/xr/warren/index.js';
import { HELP_LOOK } from './look.js';
import { device, runsOf, glyphOf, colorOf } from './device.js';
import { drawGlyph } from './glyphs.js';

// Lane ONBOARD: under the title one line says how a row is picked (the trigger's glyph and colour, COPY.optionsHow),
// and the foot names the options button of the held device with its key (COPY.optionsFoot; left out on a device
// with no such button, where the close row is the way).

export const OPTIONS_W = 1700;
export const ROW_KEYS = Object.freeze(['close', 'help', 'menu', 'pictures', 'words', 'doors', 'exit']);

/**
 * The rows for a place. menuWords: the words of the Drift row that opens the dome's A menu (null leaves it out).
 * mine (lane MINE, pass 17): the pictures and words rows (core/mine.js mineRows: { key, kind: 'choice', label,
 * value, choices: [{ id, label, on }], hint }), put after the help rows and before the way back and the exit.
 */
export function optionRows(where, { menuWords = null, mine = null } = {}) {
  const o = COPY.options;
  // pass 22 (lane CARDS): in Play the help row shows the recap card, and says so
  const rows = [{ key: 'close', label: o.close }, { key: 'help', label: where === 'play' ? o.helpPlay : o.help }];
  if (where === 'drift' && typeof menuWords === 'string' && menuWords) rows.push({ key: 'menu', label: menuWords });
  for (const r of Array.isArray(mine) ? mine : []) {
    if (r && r.kind === 'choice' && Array.isArray(r.choices) && r.choices.length) rows.push(r);
    // lane DOME: a plain row a provider hands over (the Session screen's reset), pressed through the provider's pick
    else if (r && r.kind === 'action' && r.key && r.label) rows.push({ key: r.key, label: r.label, action: true });
  }
  rows.push({ key: 'doors', label: o.doors }, { key: 'exit', label: o.exit, exit: true });
  return rows;
}
/** Lane MINE: what a row looks like, so the panel is built again only when a row's words change (a value change
 *  redraws the panel once, never rebuilds it). */
export const rowsKey = (rows) => rows.map((r) => (r.kind === 'choice' ? `${r.key}[${r.choices.map((c) => c.id + (c.on ? '' : '-')).join('/')}|${r.hint || ''}]` : `${r.key}=${r.label || ''}`)).join(',');   // pass 22: a row's words too (the help row reads otherwise in Play)

export function optionsLayout(kit, rows, ctx, dev = device()) {
  const css = kit.CSS_PX;
  const px = (v) => Math.round(v * css);
  const W = OPTIONS_W, m = px(14), padX = px(26), padY = px(20);
  const titlePx = kit.textPx('title');
  const rowPx = kit.textPx(1.55);
  const rowH = Math.round(rowPx * 1.9);
  const gap = px(10);
  let y = m + padY;
  const title = { y, h: Math.round(titlePx * 1.5), px: titlePx };
  y += title.h;
  // a glyph and its wrapped line ([control, words] of COPY), or null when the device has no such control
  const footPx = kit.textPx(1.25), glyph = Math.round(footPx * 1.5), lineH = Math.round(footPx * 1.3);
  const lineOf = ([control, words], show = true) => {
    const runs = show ? runsOf(words, control, dev) : null;
    if (!runs) return { y, h: 0, lines: null };
    const lines = wrapRuns(ctx, runs, { px: footPx, weight: 500, boldWeight: 800, maxW: W - 2 * m - 2 * padX - glyph - px(10) });
    return { y, h: Math.max(glyph, lines.length * lineH) + px(6), lines, control };
  };
  const how = lineOf(COPY.optionsHow);
  y += how.h + px(4);
  const items = rows.map((r) => {
    const it = { ...r, x: m + padX, y, w: W - 2 * m - 2 * padX, h: rowH };
    if (r.kind === 'choice') {
      // lane MINE: the label on the left, one pill per choice, and the hint wrapped under them
      // lane DOME: a label longer than a quarter of the row takes the room it needs (the pills share the rest)
      let need = 0;
      try { if (ctx && ctx.measureText) { ctx.font = fontStr(rowPx, 700); need = ctx.measureText(String(r.label || '')).width + px(16); } } catch (e) { need = 0; }
      const labelW = Math.round(Math.max(it.w * 0.25, Math.min(it.w * 0.4, need || 0))), pgap = px(10);
      const pw = (it.w - labelW - pgap * r.choices.length) / r.choices.length;
      it.labelW = labelW;
      it.pills = r.choices.map((c, i) => ({ ...c, x: it.x + labelW + pgap + i * (pw + pgap), y, w: pw, h: rowH }));
      it.hintLines = r.hint ? wrapRuns(ctx, [{ text: r.hint }], { px: footPx, weight: 500, boldWeight: 800, maxW: it.w - px(20) }) : [];
      it.hintY = y + rowH + px(6);
      it.h = rowH + (it.hintLines.length ? px(6) + it.hintLines.length * lineH : 0);
    }
    y += it.h + gap;
    return it;
  });
  const foot = lineOf(COPY.optionsFoot, dev.button || dev.kind === 'desk');
  y += foot.h + padY - px(4);
  return { W, H: Math.round(y + m), m, padX, title, rowPx, rowH, items, foot, how, glyph, footPx, lineH, dev };
}

function rowWidget({ kit, item, px, onPress }) {
  const css = kit.CSS_PX;
  const wd = kit.button({ x: item.x, y: item.y, w: item.w, h: item.h, label: item.label, onPress });
  wd.kind = 'option-row';
  wd.key = item.key;
  wd.draw = (c) => {
    if (!wd.visible) return;
    const hot = wd.state.hover || wd.state.pressed;
    c.save();
    if (hot) { c.shadowColor = HELP_LOOK.rowHotGlow; c.shadowBlur = 18 * css; }
    const ring = item.exit ? HELP_LOOK.yellow : hot ? HELP_LOOK.rowHot : HELP_LOOK.rowRing;
    const ringW = (item.exit ? 2.6 : hot ? 2.2 : 1.3) * css;
    kit.plate(c, wd.x, wd.y, wd.w, wd.h, { radius: wd.h / 2, fill: hot ? HELP_LOOK.rowHotFill : null, ring, ringWidth: ringW });
    if (hot && item.exit) kit.plate(c, wd.x, wd.y, wd.w, wd.h, { radius: wd.h / 2, ring: HELP_LOOK.yellow, ringWidth: 3.2 * css });
    c.shadowBlur = 0;
    c.textAlign = 'center'; c.textBaseline = 'middle';
    c.font = fontStr(px, item.exit ? 900 : 600);
    c.fillStyle = item.exit ? HELP_LOOK.yellow : HELP_LOOK.text;
    if (item.exit) { c.shadowColor = HELP_LOOK.yellowGlow; c.shadowBlur = px * 0.3; }
    c.fillText(item.label, wd.x + wd.w / 2, wd.y + wd.h / 2);
    c.restore();
  };
  return wd;
}

/** Lane MINE: one choice of a pictures or words row: lit when the ray rests on it (its quad), filled when it is the
 *  value in force (read at draw time, so a pick redraws the panel once), dim and not pressable when not offered. */
function pillWidget({ kit, row, pill, px, valueOf, onPress }) {
  const css = kit.CSS_PX;
  const wd = kit.button({ x: pill.x, y: pill.y, w: pill.w, h: pill.h, label: pill.label, enabled: !!pill.on, onPress });
  wd.kind = 'option-choice';
  wd.key = row.key + ':' + pill.id;
  wd.draw = (c) => {
    if (!wd.visible) return;
    const hot = pill.on && (wd.state.hover || wd.state.pressed);
    const picked = valueOf(row.key) === pill.id;
    c.save();
    c.globalAlpha = pill.on ? 1 : 0.38;
    if (hot) { c.shadowColor = HELP_LOOK.rowHotGlow; c.shadowBlur = 18 * css; }
    const ring = hot ? HELP_LOOK.rowHot : picked ? HELP_LOOK.edge : HELP_LOOK.rowRing;
    kit.plate(c, wd.x, wd.y, wd.w, wd.h, { radius: wd.h / 2, fill: picked ? HELP_LOOK.verbBg : hot ? HELP_LOOK.rowHotFill : null, ring,
      ringWidth: (picked ? 2.8 : hot ? 2.2 : 1.3) * css });
    c.shadowBlur = 0;
    c.textAlign = 'center'; c.textBaseline = 'middle';
    c.font = fontStr(px, picked ? 800 : 600);
    c.fillStyle = picked ? HELP_LOOK.verbText : HELP_LOOK.text;
    c.fillText(pill.label, wd.x + wd.w / 2, wd.y + wd.h / 2);
    c.restore();
  };
  return wd;
}

export function buildOptionsPanel({ THREE, kit, rows, onPick = null, onChoice = null, valueOf = null, createCanvas = null, renderOrder = 1016 } = {}) {
  const L = optionsLayout(kit, rows, (createCanvas ? createCanvas(8, 8) : document.createElement('canvas')).getContext('2d'));
  const css = kit.CSS_PX;
  const panel = kit.createPanel({ THREE, width: L.W, height: L.H, name: 'house-help-options', background: null, overlay: true,
    renderOrder, ...(createCanvas ? { createCanvas } : {}) });
  panel.add(kit.paint({ x: 0, y: 0, w: L.W, h: L.H, key: 'options', draw: (c) => {
    c.save();
    c.shadowColor = HELP_LOOK.edgeGlow; c.shadowBlur = 22 * css;
    kit.plate(c, L.m, L.m, L.W - 2 * L.m, L.H - 2 * L.m, { radius: 16 * css, fill: HELP_LOOK.panelBg });
    c.restore();
    kit.plate(c, L.m, L.m, L.W - 2 * L.m, L.H - 2 * L.m, { radius: 16 * css, ring: HELP_LOOK.edge, ringWidth: 2.2 * css });
    c.save();
    c.textAlign = 'center'; c.textBaseline = 'middle';
    c.font = fontStr(L.title.px, 800);
    c.fillStyle = HELP_LOOK.title;
    c.shadowColor = HELP_LOOK.titleGlow; c.shadowBlur = 14 * css;
    c.fillText(COPY.options.title, L.W / 2, L.title.y + L.title.h / 2);
    c.shadowBlur = 0;
    c.textAlign = 'left';
    // a glyph and its line: the control's word bold in the control's colour (the options button as the Y line's key)
    for (const at of [L.how, L.foot]) {
      if (!at.lines) continue;
      const x = L.m + L.padX, top = at.y + (at.h - at.lines.length * L.lineH) / 2;
      drawGlyph(c, at.control === 'options' ? { name: 'key', key: L.dev.key } : glyphOf(at.control, L.dev), x, at.y + (at.h - L.glyph) / 2, L.glyph, colorOf(at.control));
      at.lines.forEach((ln, i) => { for (const p of ln.parts) { c.font = fontStr(L.footPx, p.bold ? 800 : 500); c.fillStyle = p.color || HELP_LOOK.lede; c.fillText(p.text, x + L.glyph + 10 * css + p.x, top + i * L.lineH + L.lineH / 2); } });
    }
    // lane MINE: a choice row's label and its hint (the pills are widgets of their own)
    for (const it of L.items) {
      if (it.kind !== 'choice') continue;
      c.textAlign = 'left'; c.textBaseline = 'middle';
      c.font = fontStr(L.rowPx, 700);
      c.fillStyle = HELP_LOOK.text;
      c.fillText(it.label, it.x + 10 * css, it.y + L.rowH / 2);
      c.textBaseline = 'middle';
      it.hintLines.forEach((ln, i) => { for (const p of ln.parts) { c.font = fontStr(L.footPx, 500); c.fillStyle = HELP_LOOK.sub; c.fillText(p.text, it.x + 10 * css + p.x, it.hintY + i * L.lineH + L.lineH / 2); } });
    }
    c.restore();
  } }));
  const value = typeof valueOf === 'function' ? valueOf : (key) => { const it = L.items.find((x) => x.key === key); return it ? it.value : null; };
  const widgets = [];
  for (const item of L.items) {
    if (item.kind === 'choice') {
      // lane DOME: a row of four pills (the Session screen's) takes a slightly smaller word so the longest fits its pill
      const pillPx = Math.round(L.rowPx * (item.pills.length > 3 ? 0.76 : 0.86));
      for (const pill of item.pills) widgets.push(panel.add(pillWidget({ kit, row: item, pill, px: pillPx, valueOf: value,
        onPress: () => { if (onChoice) onChoice(item.key, pill.id); } })));
      continue;
    }
    widgets.push(panel.add(rowWidget({ kit, item, px: L.rowPx, onPress: () => { if (onPick) onPick(item.key); } })));
  }
  return { panel, layout: L, rows: widgets };
}
