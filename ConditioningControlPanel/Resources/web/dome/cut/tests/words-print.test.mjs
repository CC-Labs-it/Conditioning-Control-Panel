// Lane STAGE (round 9): the words lane in theater mode, no browser. In 'deeper' a long text, a label and a say are
// printed flat on the video for their span (words/print.js), stacked on their own rows and never overlapping, never
// flying and never targets; a short text is the play lane's; in every theater mode the shooter's own words are not
// placed; 'play' places them as before.
import test from 'node:test';
import assert from 'node:assert/strict';
import { createCut, SHOW } from '../core/contract.js';
import { mount } from '../words/index.js';
import { printsHere, freeRow, rowSpot, printOpacity, printPose, rowsOverlap, PRINT } from '../words/print.js';
import { makePose, PATH } from '../words/cursor.js';

const DT = 1 / 60;
const E = (id, at, end, cue, more = {}) => ({ id, at, end, cue, k: 1, ramp: 0, text: null, pattern: null, ...more });

test('what prints: a text of SHOW.printS or longer, a label and a say; a short text and the room cues do not', () => {
  assert.equal(printsHere(E('a', 1, 1 + SHOW.printS, 'text', { text: 'x' })), true);
  assert.equal(printsHere(E('a', 1, 1.5, 'text', { text: 'x' })), false);
  assert.equal(printsHere(E('a', 1, 9, 'label', { text: "don't blink" })), true);
  assert.equal(printsHere(E('a', 1, 9, 'say', { text: 'say yes' })), true);
  for (const c of ['flash', 'spiral', 'pink', 'shake', 'haptic', 'bubbles']) assert.equal(printsHere(E('a', 1, 9, c, { text: 'x' })), false, c);
});

test('rows: every print at once has its own row, the rows never overlap, a fifth waits for none and is skipped', () => {
  const used = new Array(PRINT.rows).fill(false);
  const poses = [];
  for (let i = 0; i < PRINT.rows; i++) {
    const r = freeRow(used);
    assert.equal(r, i);
    used[r] = true;
    poses.push(printPose('a rather long label to print', rowSpot(r, { el: 18, halfEl: 30 }), makePose()));
  }
  assert.equal(freeRow(used), -1);
  // the first row in the picture's upper half (its own captions sit lower), each next one a row below, all finite
  const face = { el: 18, halfEl: 30 };
  const r0 = rowSpot(0, face), r1 = rowSpot(1, face);
  assert.ok(Number.isFinite(r0.el) && Number.isFinite(r1.el));
  assert.ok(r0.el > face.el && r0.el < face.el + face.halfEl / 2, 'row 0 at ' + r0.el);
  assert.ok(Math.abs(r0.el - r1.el - PRINT.rowDeg) < 1e-9);
  for (const p of poses) assert.ok(Number.isFinite(p.pos.x) && Number.isFinite(p.pos.y) && Number.isFinite(p.pos.z));
  for (let i = 0; i < poses.length; i++) for (let j = i + 1; j < poses.length; j++) assert.equal(rowsOverlap(poses[i], poses[j]), false, i + ' and ' + j);
  // a long label is drawn smaller to stay inside the picture
  const long = printPose('x'.repeat(60), rowSpot(0), makePose());
  assert.ok(long.hw <= PATH.maxHalfWVideo + 1e-6);
});

test('a print rises in, holds for its span and goes softly after its end, never a cut', () => {
  assert.equal(printOpacity(0.9, 1, 5), 0);
  assert.ok(printOpacity(1.1, 1, 5) > 0 && printOpacity(1.1, 1, 5) < 1);
  assert.equal(printOpacity(3, 1, 5), 1);
  assert.ok(printOpacity(5 + PRINT.fadeS / 2, 1, 5) > 0.3);
  assert.equal(printOpacity(5 + PRINT.fadeS, 1, 5), 0);
});

async function setup(mode) {
  const cut = createCut();
  cut.setMode(mode);
  const h = await mount({ cut, dome: { preset: { id: 'trance', words: ['RELAX', 'DEEPER', 'OBEY', 'SINK'] } }, params: null });
  h.frame(DT);
  cut.setPhase('play');
  return { cut, h };
}

test('deeper, mounted: the long text, the label and the say print on their rows for their spans; the short text does not; nothing is a target', async () => {
  const { cut, h } = await setup('deeper');
  cut.setShow([E('l', 1, 6, 'label', { text: "don't blink" }), E('t', 2, 4, 'text', { text: 'made up words' }), E('s', 2.5, 3.5, 'say', { text: 'say yes' }),
    E('q', 2.6, 2.8, 'text', { text: 'quick' })]);
  const seen = {};
  for (let i = 0; i < 8 * 60; i++) {
    cut.tick(DT); h.frame(DT);
    const t = cut.time();
    const s = h.api.state();
    for (const p of s.prints) { (seen[p.id] || (seen[p.id] = { first: t, last: t, rows: new Set() })).last = t; seen[p.id].rows.add(p.row); }
    if (t > 3 && t < 3.4) {
      assert.equal(s.prints.length, 3, 'three at once');
      assert.equal(new Set(s.prints.map((p) => p.row)).size, 3, 'each on its own row');
    }
    assert.equal(cut.live.words.n, 0, 'a print is never a target');
  }
  assert.deepEqual(Object.keys(seen).sort(), ['l', 's', 't']);
  assert.ok(Math.abs(seen.l.first - 1) < 0.05 && seen.l.last >= 6 && seen.l.last <= 6 + PRINT.fadeS + 0.05, JSON.stringify([seen.l.first, seen.l.last]));
  for (const k of Object.keys(seen)) assert.equal(seen[k].rows.size, 1, 'a print keeps its row');
  const st = h.api.state();
  assert.equal(st.mode, 'theater');
  assert.equal(st.planned, 0, 'the shooter\'s own words are not placed');
  assert.equal(st.printed, 3);
  h.dispose();
});

test('watch and bubbles place no word; play places the shooter\'s words as before', async () => {
  for (const mode of ['watch', 'bubbles']) {
    const { cut, h } = await setup(mode);
    cut.setShow([E('l', 1, 6, 'label', { text: "don't blink" })]);
    for (let i = 0; i < 120; i++) { cut.tick(DT); h.frame(DT); }
    const s = h.api.state();
    assert.equal(s.planned, 0, mode);
    assert.equal(s.prints.length, 0, mode + ': only deeper performs');
    h.dispose();
  }
  const { cut, h } = await setup('play');
  for (let i = 0; i < 60; i++) { cut.tick(DT); h.frame(DT); }
  assert.equal(h.api.state().mode, 'plan');
  assert.ok(h.api.state().planned > 0, 'the shooter places its words in play');
  h.dispose();
});

test('round 9b: a print the clock starts inside is rejoined once, rising from now; a second rejoin keeps the same print', async () => {
  const cut = createCut();
  cut.setMode('deeper');
  let T = 5;
  cut.setClock(() => T);
  const h = await mount({ cut, dome: { preset: { id: 'trance', words: ['RELAX'] } }, params: null });
  cut.setShow([E('l', 1, 9, 'label', { text: "don't blink" })]);
  h.frame(DT);
  cut.setPhase('play');
  h.frame(DT);
  let p = h.api.state().prints;
  assert.equal(p.length, 1, 'rejoined');
  assert.ok(p[0].opacity < 0.5, 'it rises in from now, not at full at once: ' + p[0].opacity);
  for (let i = 0; i < 40; i++) { T += DT; cut.tick(DT); h.frame(DT); }
  cut.reshow();
  for (let i = 0; i < 5; i++) { T += DT; cut.tick(DT); h.frame(DT); }
  p = h.api.state().prints;
  assert.equal(p.length, 1, 'still one print');
  assert.equal(p[0].opacity, 1, 'and it did not fade');
  assert.equal(h.api.state().printed, 1);
  h.dispose();
});
