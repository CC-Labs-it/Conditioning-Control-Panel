/* ============================================================================
 * dome/house/help/glyphs.js - the controls drawn as the real thing (lane
 * ONBOARD): a round key with its letter, a trigger, a stick with the arrows of
 * the way to push it, an eye for looking, a ray onto a target for pointing, a
 * pinch, a mouse, and the face of a controller with the taught button lit.
 * Each is drawn into the square (x, y, s) in the colour of its control
 * (device.js INK), so a control looks the same wherever it is named. Canvas
 * paths only: node tests draw them into a stub.
 * ==========================================================================*/

import { fontStr } from '../../../dtrh/engine/xr/warren/index.js';

const DARK = '#1a1206';

/** A rounded bar's path (the Space bar). */
function roundBar(c, x, y, w, h, r) {
  c.beginPath();
  c.moveTo(x + r, y); c.lineTo(x + w - r, y); c.quadraticCurveTo(x + w, y, x + w, y + r); c.lineTo(x + w, y + h - r);
  c.quadraticCurveTo(x + w, y + h, x + w - r, y + h); c.lineTo(x + r, y + h); c.quadraticCurveTo(x, y + h, x, y + h - r);
  c.lineTo(x, y + r); c.quadraticCurveTo(x, y, x + r, y); c.closePath();
}
const DIM = 'rgba(255, 255, 255, 0.5)';

/** g = { name, key?, dir? } (device.js glyphOf). hot brightens the glow. */
export function drawGlyph(c, g, x, y, s, color, { hot = false, glow = true } = {}) {
  // pass 22: the left hand's grip is the right one's mirror (dir 'l')
  const flip = g.name === 'grip' && g.dir === 'l';
  const X = (u) => x + (flip ? 1 - u : u) * s, Y = (v) => y + v * s;
  const ink = (col, w = 0.07) => { c.fillStyle = col; c.strokeStyle = col; c.lineWidth = Math.max(2, s * w); };
  const disc = (u, v, r, fill = true) => { c.beginPath(); c.arc(X(u), Y(v), r * s, 0, Math.PI * 2); c.closePath(); if (fill) c.fill(); else c.stroke(); };
  const line = (...p) => { c.beginPath(); c.moveTo(X(p[0]), Y(p[1])); for (let i = 2; i < p.length; i += 2) c.lineTo(X(p[i]), Y(p[i + 1])); c.stroke(); };
  const curve = (p, fill) => { c.beginPath(); c.moveTo(X(p[0]), Y(p[1])); for (let i = 2; i < p.length; i += 4) c.quadraticCurveTo(X(p[i]), Y(p[i + 1]), X(p[i + 2]), Y(p[i + 3])); if (fill) { c.closePath(); c.fill(); } else c.stroke(); };
  const head = (u, v, du, dv) => { c.beginPath(); c.moveTo(X(u + du * 0.17), Y(v + dv * 0.17)); c.lineTo(X(u - dv * 0.15), Y(v + du * 0.15)); c.lineTo(X(u + dv * 0.15), Y(v - du * 0.15)); c.closePath(); c.fill(); };
  const letter = (t, u, v, px) => { c.shadowBlur = 0; c.fillStyle = DARK; c.textAlign = 'center'; c.textBaseline = 'middle'; c.font = fontStr(px, 900, false); c.fillText(t, X(u), Y(v) + px * 0.04); };
  c.save();
  c.lineCap = 'round'; c.lineJoin = 'round';
  if (glow) { c.shadowColor = color; c.shadowBlur = s * (hot ? 0.42 : 0.2); c.shadowOffsetY = 0; }
  ink(color);
  if (g.name === 'key') {                       // the round key, its letter in dark ink (three bars when the key has none)
    disc(0.5, 0.5, 0.48);
    if (g.key) letter(g.key, 0.5, 0.5, s * 0.6);
    else { c.shadowBlur = 0; c.fillStyle = DARK; for (const v of [0.34, 0.5, 0.66]) c.fillRect(x + s * 0.28, Y(v) - s * 0.04, s * 0.44, s * 0.08); }
  } else if (g.name === 'trigger') {            // a grip from the side, dim, with the trigger under the index finger lit
    c.shadowBlur = 0; ink(DIM, 0.2); line(0.14, 0.26, 0.86, 0.26); line(0.3, 0.3, 0.2, 0.86);
    ink(color); if (glow) c.shadowBlur = s * 0.3;
    curve([0.46, 0.42, 0.56, 0.42, 0.68, 0.42, 0.68, 0.7, 0.44, 0.8, 0.54, 0.62, 0.46, 0.42], true);
  } else if (g.name === 'stick') {              // the stick from above, with the arrows of the way to push
    disc(0.5, 0.5, 0.2, false); disc(0.5, 0.5, 0.09);
    if (g.dir === 'lr') { head(0.82, 0.5, 1, 0); head(0.18, 0.5, -1, 0); } else if (g.dir === 'ud') { head(0.5, 0.18, 0, -1); head(0.5, 0.82, 0, 1); }
  } else if (g.name === 'eye') {
    curve([0.04, 0.5, 0.5, 0.02, 0.96, 0.5, 0.5, 0.98, 0.04, 0.5], false); disc(0.5, 0.5, 0.15);
  } else if (g.name === 'aim') {                // a dashed ray, its arrow on a target
    line(0.06, 0.94, 0.16, 0.84); line(0.26, 0.74, 0.36, 0.64); head(0.42, 0.58, 0.7, -0.7); disc(0.72, 0.28, 0.2, false); disc(0.72, 0.28, 0.06);
  } else if (g.name === 'pinch') {              // a finger and a thumb meeting
    ink(color, 0.14); line(0.1, 0.2, 0.62, 0.46); line(0.1, 0.82, 0.62, 0.56);
    ink(color, 0.05); line(0.8, 0.5, 0.96, 0.5); line(0.78, 0.36, 0.9, 0.24); line(0.78, 0.64, 0.9, 0.76);
  } else if (g.name === 'mouse') {
    c.beginPath(); c.arc(X(0.5), Y(0.36), s * 0.24, Math.PI, 0); c.lineTo(X(0.74), Y(0.66)); c.arc(X(0.5), Y(0.66), s * 0.24, 0, Math.PI); c.closePath(); c.stroke();
    c.beginPath(); c.moveTo(X(0.5), Y(0.36)); c.arc(X(0.5), Y(0.36), s * 0.24, Math.PI, Math.PI * 1.5); c.closePath(); c.fill();
  } else if (g.name === 'pad') {                // the face of a controller: the stick on the inner side, the two round buttons of the left controller, the upper one lit
    c.shadowBlur = 0; ink(DIM, 0.05);
    disc(0.5, 0.44, 0.42, false); disc(0.72, 0.4, 0.09, false); line(0.5, 0.88, 0.5, 0.98);
    disc(0.5, 0.68, 0.08, false);
    ink(color); if (glow) c.shadowBlur = s * 0.3;
    const u = 0.34, v = 0.34, r = 0.22;
    disc(u, v, r);
    if (g.key) letter(g.key, u, v, s * r * 1.5);
  } else if (g.name === 'grip') {               // pass 22: the trigger's grip from the side, dim, with the grip on the handle lit
    c.shadowBlur = 0; ink(DIM, 0.2); line(0.14, 0.26, 0.86, 0.26); line(0.3, 0.3, 0.2, 0.86);
    ink(DIM, 0.05); curve([0.46, 0.42, 0.56, 0.42, 0.68, 0.42, 0.68, 0.7, 0.44, 0.8, 0.54, 0.62, 0.46, 0.42], false);
    ink(color, 0.15); if (glow) c.shadowBlur = s * 0.3;
    line(0.4, 0.5, 0.31, 0.84);
  } else if (g.name === 'swing') {              // pass 22: a beam from the hand, with two fading copies behind the swing
    c.shadowBlur = 0;
    for (const [u, a] of [[0.52, 0.25], [0.7, 0.5]]) { c.globalAlpha = a; ink(color, 0.05); line(0.16, 0.86, u, 0.12 + (0.7 - u) * 0.35); }
    c.globalAlpha = 1; ink(color, 0.09); if (glow) c.shadowBlur = s * 0.3;
    line(0.16, 0.86, 0.88, 0.2); disc(0.16, 0.86, 0.08);
    c.shadowBlur = 0; ink(color, 0.04);
    c.beginPath(); c.arc(X(0.16), Y(0.86), s * 0.56, -Math.PI * 0.42, -Math.PI * 0.16); c.stroke();
    head(0.66, 0.4, 0.7, 0.7);
  } else if (g.name === 'spacebar') {           // pass 22: the flat page's Space bar, a long key
    roundBar(c, X(0.04), Y(0.36), s * 0.92, s * 0.3, s * 0.1);
    c.fill();
    c.shadowBlur = 0; c.fillStyle = DARK; c.fillRect(X(0.3), Y(0.52), s * 0.4, s * 0.05);
  } else {                                      // a plain line: a four pointed spark
    curve([0.5, 0.14, 0.5, 0.5, 0.86, 0.5, 0.5, 0.5, 0.5, 0.86, 0.5, 0.5, 0.14, 0.5, 0.5, 0.5, 0.5, 0.14], true);
  }
  c.restore();
}
