/* ============================================================================
 * dome/cut/score/card.js - the results card at the end of a Play run (lane
 * SCORE, pass 15): one kit panel (one canvas quad, one draw call), shown by
 * the stream lane in place of its plain done card, the same on the cut page
 * and in Play from the house.
 *
 * Top to bottom: the difficulty and the level's title; the score, big, with
 * "new best" beside it when the score record fell; accuracy, best streak and
 * time, each marked "new best" when its record fell; the pass line (passed or
 * not passed yet on this difficulty, with what was hit and what is needed);
 * the level's three stars, easy, medium and hard, named under them, the one
 * this run earned glowing; then "again" and the way back to the levels.
 *
 *   createResultPanel({ THREE, kit, createCanvas, onAgain, onBack, backLabel })
 *     -> { panel, set(result), state, again, other }
 * result: records.js book()'s answer plus { title }.
 * ==========================================================================*/

import { DIFFS } from './records.js';
import { WORDS, scoreLabel, pctLabel, drawStar } from './look.js';
import { clockLabel } from '../stream/flow.js';

export function createResultPanel({ THREE, kit, createCanvas, onAgain, onBack, backLabel = WORDS.back, againLabel = 'again', width = 1500, renderOrder = 1012 }) {
  const { createPanel, button, paint, textPx, CSS_PX, COLORS, drawText, plate } = kit;
  const W = width, PAD = 56;
  const rowH = Math.round(textPx('body') * 1.7);
  const sm = textPx('small'), ti = textPx('title'), he = textPx('hero');
  // the rows' centres, top to bottom
  const Y = {};
  Y.head = PAD + 40;
  Y.score = Y.head + 60 + he * 0.75;
  const chipPx = sm * 0.9, chipH = chipPx * 1.45;
  Y.chip = Y.score + he * 0.8 + 36 + chipH / 2;   // the row of "new best" marks over the three numbers
  Y.value = Y.chip + chipH / 2 + 16 + ti * 0.5;
  Y.label = Y.value + ti * 0.5 + 18 + sm * 0.5;
  Y.pass = Y.label + sm * 0.5 + 56 + ti * 0.5;
  Y.need = Y.pass + ti * 0.5 + 14 + sm * 0.5;
  Y.star = Y.need + sm * 0.5 + 40 + 46;
  Y.starLabel = Y.star + 46 + 14 + sm * 0.5;
  const H = Math.round(Y.starLabel + sm * 0.5 + 44 + rowH + PAD);
  const panel = createPanel({ THREE, createCanvas, width: W, height: H, background: 'card', name: 'cut-result', renderOrder });
  const st = { title: '', difficulty: 'easy', score: 0, accuracy: 0, streak: 0, timeS: 0, passed: false, need: 0, firstPass: false,
    newBest: { score: false, accuracy: false, streak: false }, stars: { easy: false, medium: false, hard: false } };

  function chip(c, text, x, y) {
    const px = chipPx, h = chipH;
    c.font = kit.fontOf ? kit.fontOf(px, 800) : (800 + " " + px + "px sans-serif");
    const w = c.measureText(text).width + 44;
    plate(c, x - w / 2, y - h / 2, w, h, { radius: h / 2, fill: 'rgba(255, 215, 0, 0.16)', ring: COLORS.gold });
    drawText(c, text, x, y, { px, weight: 800, color: COLORS.gold, align: 'center' });
  }

  const body = panel.add(paint({ x: 0, y: 0, w: W, h: H - rowH - PAD, key: '', draw: (c) => {
    drawText(c, st.title ? `${st.difficulty}  ·  ${st.title}` : st.difficulty, W / 2, Y.head, { px: textPx('body'), weight: 700, color: COLORS.hudText, align: 'center', maxW: W - PAD * 2 });
    const s = scoreLabel(st.score);
    drawText(c, s, W / 2, Y.score, { px: he * 1.3, weight: 900, color: COLORS.gold, align: 'center', glow: COLORS.goldGlow, glowBlur: 20 * CSS_PX });
    if (st.newBest.score) {
      c.font = kit.fontOf ? kit.fontOf(he * 1.3, 900) : (900 + " " + he * 1.3 + "px sans-serif");
      chip(c, WORDS.newBest, W / 2 + c.measureText(s).width / 2 + 40 + chipH * 1.6, Y.score);
    }
    // three numbers in three columns, each with its name under it and "new best" over it when its record fell
    const cols = [
      [pctLabel(st.accuracy), WORDS.accuracy, st.newBest.accuracy],
      [String(st.streak), WORDS.streak, st.newBest.streak],
      [clockLabel(st.timeS) || '0:00', WORDS.time, false],
    ];
    cols.forEach(([v, name, best], i) => {
      const x = W * (i + 1) / 4;
      drawText(c, v, x, Y.value, { px: ti, weight: 800, color: '#ffffff', align: 'center' });
      drawText(c, name, x, Y.label, { px: sm, weight: 600, color: COLORS.hudText, alpha: 0.75, align: 'center' });
      if (best) chip(c, WORDS.newBest, x, Y.chip);
    });
    drawText(c, st.passed ? WORDS.passed(st.difficulty) : WORDS.notPassed(st.difficulty), W / 2, Y.pass,
      { px: ti, weight: 800, color: st.passed ? COLORS.streak : COLORS.hudText, alpha: st.passed ? 1 : 0.85, align: 'center' });
    drawText(c, WORDS.need(pctLabel(st.accuracy), pctLabel(st.need)), W / 2, Y.need, { px: sm, weight: 600, color: COLORS.hudText, alpha: 0.8, align: 'center', maxW: W - PAD * 2 });
    const step = 230, r = 46;
    DIFFS.forEach((d, i) => {
      const x = W / 2 + (i - 1) * step;
      const fresh = st.firstPass && d === st.difficulty;
      drawStar(c, x, Y.star, r, st.stars[d], { glow: fresh ? 34 * CSS_PX : 0, line: 1.6 * CSS_PX });
      drawText(c, d, x, Y.starLabel, { px: sm, weight: d === st.difficulty ? 800 : 600, color: COLORS.hudText, alpha: d === st.difficulty ? 1 : 0.7, align: 'center' });
    });
  } }));
  body.hit = () => null;
  const bw = Math.round(textPx('body') * 9.4);   // "back to the levels" whole, at the buttons' size
  const again = panel.add(button({ x: W / 2 - bw - 20, y: H - PAD - rowH, w: bw, h: rowH, label: againLabel, primary: true, onPress: () => onAgain && onAgain() }));
  const other = panel.add(button({ x: W / 2 + 20, y: H - PAD - rowH, w: bw, h: rowH, label: backLabel, onPress: () => onBack && onBack() }));
  return {
    panel,
    set(v = {}) {
      for (const k of Object.keys(st)) if (v[k] !== undefined) st[k] = typeof st[k] === 'object' ? { ...st[k], ...v[k] } : v[k];
      if (v.backLabel !== undefined) other.set({ label: v.backLabel });
      body.set({ key: JSON.stringify(st) });
    },
    get state() { return JSON.parse(JSON.stringify(st)); },
    again, other,
  };
}
