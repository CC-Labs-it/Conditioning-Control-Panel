/* ============================================================================
 * dome/cut/play/chainFx.js - the count at a target a chain pops (pass 27,
 * lane CHAIN). Pure but for the text layer handed to draw(): no three.js, no
 * DOM, so node tests drive it bare.
 *
 * The owner: "we should also sho an indicator on why the cards chain togheter,
 * we need cues , visually". While Chain is the Rush's buff a target the player
 * shot sends an arc to the nearest target (buffFx.js, the wide violet arc that
 * runs there) and that target pops when the arc arrives. This file says how
 * far the chain has come: a small "chain 2" at the first target the arc pops
 * and "chain 3" at the second (the target the player shot is 1), lowercase, in
 * the chain's own violet, rising a little and gone in about a second.
 *
 * It listens to the contract's own events and needs nothing from the play
 * lane but one draw a frame: 'chain' { id, hop } says which target an arc is
 * on its way to, and the 'pop', 'cut' or 'wordcut' of that target by 'chain'
 * says where it went. A chain that only knocks a bar off a barred card pops
 * nothing, so it shows no count.
 *
 * THE PERFORMANCE LAW: no draw of its own (the play lane's text layer, one
 * atlas, already drawn), nothing allocated in a frame. Comfort: a count rises
 * over BUFF.countInS (0.3 s) and falls over BUFF.countOutS; nothing flashes.
 * ==========================================================================*/

import { BUFF, CHAIN_RGB, countLook } from './buff.js';

/** The words of the count, as the text layer's tokens: 'chain' is one of teach.js' words, the digits are text.js'. */
export const CHAIN_WORD = 'chain';
export const chainLabel = (hop) => CHAIN_WORD + ' ' + (Math.max(1, Math.floor(Number(hop) || 1)) + 1);

const _look = { alpha: 0, rise: 0, done: true };
const _one = [''];
const DIGIT = Object.freeze(['0', '1', '2', '3', '4', '5', '6', '7', '8', '9']);

/**
 * createChainCount({ cut, cap }) -> { draw(text, eye, dt), live(), stats(), clear(), dispose() }
 * cut: the contract (its on() answers an off function). draw is called once a frame while the text layer is being
 * written; eye is the eye in the field ({ x, y, z }).
 */
export function createChainCount({ cut = null, cap = BUFF.counts } = {}) {
  // the arcs on their way: which target, which jump
  const due = [];
  for (let i = 0; i < 8; i++) due.push({ id: '', hop: 0, live: false, n: 0 });
  // the counts showing
  const recs = [];
  for (let i = 0; i < cap; i++) recs.push({ live: false, age: 0, hop: 1, x: 0, y: 0, z: 0 });
  let serial = 0, shown = 0, liveN = 0;
  const offs = [];

  function onChain(e) {
    if (!e || e.id == null) return;
    let k = due.find((q) => !q.live);
    if (!k) k = due.reduce((m, q) => (q.n < m.n ? q : m));   // the oldest gives way
    k.live = true; k.id = String(e.id); k.hop = Math.max(1, Math.floor(Number(e.hop) || 1)); k.n = ++serial;
  }
  function onDestroyed(e) {
    if (!e || e.by !== 'chain' || !e.point) return;
    const id = String(e.id);
    const d = due.find((q) => q.live && q.id === id);
    if (!d) return;
    d.live = false;
    let k = recs.find((q) => !q.live);
    if (!k) k = recs.reduce((m, q) => (q.age > m.age ? q : m));
    k.live = true; k.age = 0; k.hop = d.hop; k.x = e.point.x; k.y = e.point.y; k.z = e.point.z;
    shown++;
  }
  function clear() { for (const k of recs) k.live = false; for (const d of due) d.live = false; liveN = 0; }
  if (cut && typeof cut.on === 'function') {
    offs.push(cut.on('chain', onChain), cut.on('pop', onDestroyed), cut.on('cut', onDestroyed), cut.on('wordcut', onDestroyed));
    offs.push(cut.on('phase', (p) => { if (p !== 'play') clear(); }));
  }

  /** Step the counts by dt and write the live ones to the text layer, turned to the eye. Answers how many show. */
  function draw(text, eye, dt) {
    let n = 0;
    const d = Math.max(0, Number(dt) || 0);
    for (const k of recs) {
      if (!k.live) continue;
      k.age += d;
      countLook(k.age, _look);
      if (_look.done) { k.live = false; continue; }
      n++;
      if (!text || !eye) continue;
      const ex = eye.x - k.x, ey = eye.y - k.y, ez = eye.z - k.z;
      const dist = Math.max(0.5, Math.hypot(ex, ey, ez));
      // the line's right, square to the way to the eye and level
      let rx = ez, rz = -ex;
      const L = Math.hypot(rx, rz) || 1; rx /= L; rz /= L;
      const h = BUFF.countH * dist;
      const y = k.y + (BUFF.countUpM + BUFF.countRiseM * _look.rise) * dist;
      // the word, a space, the number (laid out as teach.js lays a line: each token by its own measured width)
      const num = DIGIT[Math.min(9, k.hop + 1)];
      _one[0] = CHAIN_WORD; const w0 = text.widthOf(_one, 1, h);
      _one[0] = num; const w1 = text.widthOf(_one, 1, h * BUFF.countNumK);
      const gap = h * 0.28, W = w0 + gap + w1;
      const r = CHAIN_RGB.text[0] / 255, g = CHAIN_RGB.text[1] / 255, b = CHAIN_RGB.text[2] / 255;
      const m0 = -W / 2 + w0 / 2, m1 = W / 2 - w1 / 2;
      text.glyph(CHAIN_WORD, k.x + rx * m0, y, k.z + rz * m0, h, r, g, b, _look.alpha);
      text.glyph(num, k.x + rx * m1, y, k.z + rz * m1, h * BUFF.countNumK, r, g, b, _look.alpha);
    }
    liveN = n;
    return n;
  }

  return {
    draw, clear,
    live: () => liveN,
    stats: () => ({ shown, live: liveN, waiting: due.reduce((m, q) => m + (q.live ? 1 : 0), 0),
      ages: recs.filter((q) => q.live).map((q) => ({ hop: q.hop, age: Math.round(q.age * 1000) / 1000 })) }),
    dispose() { for (const off of offs) { try { off(); } catch (e) { /* ignore */ } } offs.length = 0; clear(); },
  };
}
