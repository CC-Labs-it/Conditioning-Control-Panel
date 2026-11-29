// Trails under a finger (ui/unlocks/basics/touch-trail.js + trail-renderer.js): the tap form, its ring layout and caps.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import {
  TOUCH_TRAIL, trailForm, touchWanted, ringPoints, ringSamples, tapGate, wordRadii, inRect,
  ringAlpha, ringDone, wordRingLayout, createWordRings, fitRing,
} from '../ui/unlocks/basics/touch-trail.js';
import { createTrailRenderer } from '../ui/unlocks/basics/trail-renderer.js';
import { trailCollection } from '../data/trail-collection.js';

const C = TOUCH_TRAIL;
const LIFE = C.wordIn + C.wordHold + C.wordOut;

/* A 2D context that takes any call and counts the drawing ones; enough for the renderers' own art. */
function fakeContext() {
  const calls = { fill: 0, stroke: 0, text: 0, image: 0 };
  const target = { calls, canvas: null, measureText: (t) => ({ width: String(t).length * 8 }),
    createLinearGradient: () => ({ addColorStop() {} }), createRadialGradient: () => ({ addColorStop() {} }),
    fill() { calls.fill++; }, stroke() { calls.stroke++; }, fillText() { calls.text++; }, strokeText() { calls.text++; },
    drawImage() { calls.image++; } };
  return new Proxy(target, { get: (o, k) => (k in o ? o[k] : () => {}), set: (o, k, v) => { o[k] = v; return true; } });
}
globalThis.document ??= { createElement: () => ({ width: 0, height: 0, getContext: () => fakeContext() }) };
const palette = { a: '#a58bff', b: '#ff4fa8' };

test('a finger gets the tap form; a mouse and a pen keep the cursor trail', () => {
  assert.equal(trailForm('touch'), 'touch');
  assert.equal(trailForm('mouse'), 'cursor');
  assert.equal(trailForm('pen'), 'cursor');
  assert.equal(trailForm(undefined), 'cursor');
});

test('the tap form waits while paused, calm, hidden or under a sheet', () => {
  assert.equal(touchWanted({ pointerType: 'touch' }), true);
  assert.equal(touchWanted({ pointerType: 'mouse' }), false);
  for (const k of ['paused', 'calm', 'hidden', 'covered']) assert.equal(touchWanted({ pointerType: 'touch', [k]: true }), false, k);
});

test('ring points sit on the circle with outward normals', () => {
  const pts = ringPoints(100, 200, 22, 12, .3);
  assert.equal(pts.length, 12);
  for (const p of pts) {
    assert.ok(Math.abs(Math.hypot(p.x - 100, p.y - 200) - 22) < 1e-9);
    assert.ok(Math.abs(p.nx * (p.x - 100) + p.ny * (p.y - 200) - 22) < 1e-9);
  }
  assert.equal(ringSamples(22), Math.round((2 * Math.PI * 22) / C.sampleStep));
  assert.ok(ringSamples(1) >= 8);
});

test('the tap gate keeps a gap and a cap on what is alive', () => {
  const g = tapGate({ gap: 100, alive: 3, life: 1000 });
  assert.equal(g.accept(0), true);
  assert.equal(g.accept(50), false);          // too soon
  assert.equal(g.accept(100), true);
  assert.equal(g.accept(200), true);
  assert.equal(g.accept(300), false);         // three alive
  assert.equal(g.accept(1001), true);          // the first one has faded
  g.reset();
  assert.equal(g.accept(1002), true);
});

test('ten taps a second for two seconds make at most the capped particle rings', () => {
  const g = tapGate({ gap: C.particleGap, alive: C.particleRings, life: C.particleLife });
  let made = 0;
  for (let t = 0; t < 2000; t += 100) if (g.accept(t)) made++;
  assert.ok(made <= Math.ceil(2000 / C.particleGap));
  assert.ok(g.alive <= C.particleRings);
});

test('a bare tap gets a circle; a tap on the button gets an ellipse holding the whole button', () => {
  const btn = { left: 140, top: 400, width: 150, height: 54 };
  assert.deepEqual(wordRadii(30, 30, btn), { rx: C.wordRadius, ry: C.wordRadius });
  assert.deepEqual(wordRadii(30, 30, null), { rx: C.wordRadius, ry: C.wordRadius });
  for (const [x, y] of [[215, 427], [150, 410], [285, 450]]) {
    const { rx, ry } = wordRadii(x, y, btn);
    for (const [cx, cy] of [[btn.left, btn.top], [btn.left + btn.width, btn.top], [btn.left, btn.top + btn.height], [btn.left + btn.width, btn.top + btn.height]])
      assert.ok(((cx - x) / rx) ** 2 + ((cy - y) / ry) ** 2 <= 1 + 1e-9, `corner ${cx},${cy} from ${x},${y}`);
  }
  assert.equal(inRect(139, 399, btn), false);
  assert.equal(inRect(139, 399, btn, 2), true);
});

test('a word ring comes in, holds, goes out, and a released ring fades instead of vanishing', () => {
  const ring = { at: 1000, releasedAt: null };
  assert.equal(ringAlpha(ring, 999), 0);
  assert.ok(ringAlpha(ring, 1000 + C.wordIn / 2) > 0 && ringAlpha(ring, 1000 + C.wordIn / 2) < 1);
  assert.equal(ringAlpha(ring, 1000 + C.wordIn + 10), 1);
  assert.ok(ringAlpha(ring, 1000 + LIFE - 10) < .1);
  assert.equal(ringDone(ring, 1000 + LIFE), true);
  const r2 = { at: 0, releasedAt: 400 };
  assert.equal(ringAlpha(r2, 400), 1);
  assert.ok(ringAlpha(r2, 400 + C.release / 2) > .4);
  assert.equal(ringDone(r2, 400 + C.release), true);
});

test('fast taps never pile up: at most the capped rings hold and the oldest is let go', () => {
  const rings = createWordRings();
  let made = 0;
  for (let t = 0; t < 3000; t += 90) {
    if (rings.add(200, 300, t)) made++;
    const live = rings.live(t);
    assert.ok(live.filter((r) => r.releasedAt == null).length <= C.wordRings);
    assert.ok(live.length <= C.wordRings + Math.ceil(C.release / C.wordGap) + 1);
  }
  assert.ok(made <= Math.ceil(3000 / C.wordGap));
  assert.ok(made >= 3000 / C.wordGap - 2);
});

test('the words stand round the tap, wobble and turn, and the label under them is dimmed', () => {
  const rings = createWordRings();
  const ring = rings.add(200, 300, 0, { words: 6 });
  assert.equal(ring.count, C.wordsPerRing);
  const a = wordRingLayout(ring, C.wordIn + 100), b = wordRingLayout(ring, C.wordIn + 300);
  assert.equal(a.length, C.wordsPerRing);
  for (const w of a) {
    const d = Math.hypot(w.x - 200, w.y - 300);
    assert.ok(Math.abs(d - C.wordRadius) <= C.wobble + 1, 'on the ring: ' + d);
    assert.ok(Math.abs(w.tilt) <= C.tilt + 1e-9);
  }
  assert.notDeepEqual(a.map((w) => Math.round(w.x)), b.map((w) => Math.round(w.x)));   // it turns
  // words begin pulled in and grow out
  const early = wordRingLayout(ring, 10)[0];
  assert.ok(Math.hypot(early.x - 200, early.y - 300) < C.wordRadius * .8);
  // a label box over the whole ring dims every word
  const covered = { ...ring, label: { left: 0, top: 0, width: 500, height: 600 } };
  for (const w of wordRingLayout(covered, C.wordIn + 100)) assert.ok(w.alpha <= C.labelDim + 1e-9);
  assert.deepEqual(wordRingLayout(ring, LIFE + 1), []);
});

test('every trail the shop sells plays its own art round a tap, then fades to nothing', () => {
  const ids = ['trail', 'starburst', 'word_comet', ...trailCollection.map((f) => f.id)];
  for (const id of ids) {
    for (const stage of trailCollection.some((f) => f.id === id) ? [1, 2, 3] : [1]) {
      const r = createTrailRenderer(id, stage), g = fakeContext();
      assert.equal(r.tap(200, 300, 1000, { withWords: true }), true, id);
      const n = r.draw(g, 1100, palette, true);
      assert.ok(n > 0, id + ' ' + stage + ' shows something');
      assert.ok(g.calls.fill + g.calls.stroke + g.calls.image > 0, id + ' draws');
      assert.ok(g.calls.text > 0, id + ' word ring');
      assert.equal(r.draw(fakeContext(), 1000 + 3000, palette, true), 0, id + ' fades out');
    }
  }
});

test('dust from a tap stays inside its buffer however fast the finger taps', () => {
  const r = createTrailRenderer('starburst');
  for (let t = 0; t < 4000; t += 60) r.tap(Math.random() * 400, Math.random() * 700, t);
  const n = r.draw(fakeContext(), 4000, palette, false);
  assert.ok(n <= C.particleRings * C.dust.starburst, 'alive ' + n);
});

test('a mouse path draws as it did: the tap form adds nothing until a tap', () => {
  const a = createTrailRenderer('aurora', 2), b = createTrailRenderer('aurora', 2);
  for (let i = 0; i < 30; i++) { a.move(100 + i * 6, 200 + Math.sin(i) * 20, i * 16); b.move(100 + i * 6, 200 + Math.sin(i) * 20, i * 16); }
  const ga = fakeContext(), gb = fakeContext();
  assert.equal(a.draw(ga, 500, palette, false), b.draw(gb, 500, palette, false));
  assert.deepEqual(ga.calls, gb.calls);
});

test('a word ring stays on screen: near an edge it moves in, on a narrow screen it narrows', () => {
  const view = { width: 428, height: 781 };
  assert.deepEqual(fitRing(214, 400, 56, 56, view), { x: 214, y: 400, rx: 56, ry: 56 });
  const left = fitRing(20, 400, 56, 56, view);
  assert.equal(left.x, C.edge.x + 56);
  const wide = fitRing(214, 564, 300, 131, view);
  assert.equal(wide.rx, view.width / 2 - C.edge.x);
  assert.ok(wide.x - wide.rx >= C.edge.x - 1e-9 && wide.x + wide.rx <= view.width - C.edge.x + 1e-9);
  assert.deepEqual(fitRing(5, 5, 56, 56, null), { x: 5, y: 5, rx: 56, ry: 56 });
  const rings = createWordRings();
  const r = rings.add(410, 770, 0, { view });
  for (const w of wordRingLayout(r, C.wordIn + 200)) {
    assert.ok(w.x >= C.edge.x - C.wobble - 1 && w.x <= view.width - C.edge.x + C.wobble + 1, 'x ' + w.x);
    assert.ok(w.y >= C.edge.y - C.wobble - 1 && w.y <= view.height - C.edge.y + C.wobble + 1, 'y ' + w.y);
  }
});
