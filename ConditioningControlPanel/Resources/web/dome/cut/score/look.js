/* ============================================================================
 * dome/cut/score/look.js - the stars and the numbers of the records, drawn on
 * a kit panel's canvas (lane SCORE, pass 15). Pure canvas 2D: no three.js.
 *
 * Every word the player reads about the records is in WORDS. Player copy names
 * the thing: nouns, no shorthand, dry, no exclamation marks.
 * ==========================================================================*/

import { DIFFS } from './records.js';

export const WORDS = Object.freeze({
  newBest: 'new best',
  accuracy: 'accuracy',
  streak: 'best streak',
  time: 'time',
  passed: (d) => `${d} passed`,
  notPassed: (d) => `${d} not passed yet`,
  need: (hit, need) => `${hit} of the targets hit, ${need} needed to pass`,
  back: 'back to the levels',
  best: (s) => `best ${s}`,
  totalStars: (n, of) => `${n} of ${of} stars`,
  totalPlayed: (played) => `${played} played`,
});

/** 12345 -> '12,345'. */
export function scoreLabel(n) {
  const v = Math.max(0, Math.round(Number(n) || 0));
  return String(v).replace(/\B(?=(\d{3})+(?!\d))/g, ',');
}
/** 0.823 -> '82%'. */
export const pctLabel = (a) => `${Math.floor(Math.max(0, Math.min(1, Number(a) || 0)) * 100 + 1e-9)}%`;
/** Seconds played in all, in words: '40 min', '2 h 5 min' ('under a minute' below one). */
export function playedLabel(s) {
  const m = Math.floor(Math.max(0, Number(s) || 0) / 60);
  if (m < 1) return 'under a minute';
  const h = Math.floor(m / 60), r = m % 60;
  return h ? (r ? `${h} h ${r} min` : `${h} h`) : `${m} min`;
}

/** The colours of a star: lit in the HUD's gold, unlit a dim ring. */
export const STAR = Object.freeze({ lit: '#ffd700', glow: 'rgba(255, 215, 0, 0.75)', off: 'rgba(255, 222, 240, 0.32)', offFill: 'rgba(255, 222, 240, 0.06)' });

/** One five-point star centred at cx, cy with outer radius r. */
export function drawStar(ctx, cx, cy, r, lit, { glow = 0, line = 2 } = {}) {
  ctx.save();
  ctx.beginPath();
  for (let i = 0; i < 10; i++) {
    const a = -Math.PI / 2 + i * Math.PI / 5;
    const rr = i % 2 ? r * 0.45 : r;
    const x = cx + Math.cos(a) * rr, y = cy + Math.sin(a) * rr;
    if (i) ctx.lineTo(x, y); else ctx.moveTo(x, y);
  }
  ctx.closePath();
  if (lit) {
    if (glow > 0) { ctx.shadowColor = STAR.glow; ctx.shadowBlur = glow; }
    ctx.fillStyle = STAR.lit;
    ctx.fill();
  } else {
    ctx.fillStyle = STAR.offFill;
    ctx.fill();
    ctx.lineWidth = line;
    ctx.strokeStyle = STAR.off;
    ctx.stroke();
  }
  ctx.restore();
}

/** The three stars, easy to hard, left to right from x (the first star's centre), step apart. */
export function drawStarRow(ctx, x, cy, r, stars, { step = r * 2.4, glow = 0, line = 2 } = {}) {
  DIFFS.forEach((d, i) => drawStar(ctx, x + i * step, cy, r, !!(stars && stars[d]), { glow, line }));
}
