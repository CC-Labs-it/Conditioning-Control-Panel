import test from 'node:test';
import assert from 'node:assert/strict';

/* Wave 10, lane X: the census's slow-frame threshold follows the rate the session runs at. Lane F asks the headset
 * for 72 frames a second by default (option `rate`, window.__dtrhVR.rate = { supported, asked, got }), so a fixed
 * 90 Hz threshold (16.7 ms) would count every frame of a steady 72 (13.9 ms each, but any 17 to 20 ms frame) as slow.
 * Proven with a fake renderer, a fake scene and a fake clock; nothing here can say what the device's frame times are. */

const { CENSUS, displayHz, slowMsFor, createCensus, mountCensus } = await import('../engine/xr/census.js');

class Obj {
  constructor() { this.name = ''; this.children = []; this.parent = null; this.visible = true; }
  traverseVisible(fn) { fn(this); for (const c of this.children) c.traverseVisible(fn); }
}
const makeScene = () => { const s = new Obj(); s.isScene = true; return s; };
const makeRenderer = () => ({ info: { render: { calls: 2, triangles: 10, points: 0 }, memory: { textures: 0, geometries: 0 }, programs: [] } });
const clock = () => { let t = 0; const f = () => t; f.add = (v) => { t += v; }; return f; };

/** Run frames of the given periods (ms) through a census and return its published second. */
function second(c, now, periods) {
  c.frame(null);
  for (const p of periods) { now.add(p); c.frame(null); }
  return c.refresh();
}

test('displayHz: the rate the session runs at, the rate asked for until it reports one, else 90', () => {
  assert.equal(displayHz(null), 90);
  assert.equal(displayHz({}), 90);
  assert.equal(displayHz({ supported: [72, 80, 90, 120], asked: 72, got: null }), 72, 'asked, before the session reports');
  assert.equal(displayHz({ supported: [72, 90], asked: 72, got: 72 }), 72);
  assert.equal(displayHz({ supported: [72, 90], asked: null, got: 120 }), 120, '?off=rate: the device own rate');
  assert.equal(displayHz({ asked: 72, got: 90 }), 90, 'a device that kept 90 is timed at 90');
  assert.equal(displayHz({ asked: 'x', got: NaN }), 90, 'nonsense falls back');
  assert.equal(displayHz({ asked: 0, got: 1000 }), 90, 'out of range falls back');
  assert.equal(CENSUS.displayHz, 90);
});

test('slowMsFor: half a period late at the display rate', () => {
  assert.ok(Math.abs(slowMsFor(90) - 16.667) < 0.01);
  assert.ok(Math.abs(slowMsFor(72) - 20.833) < 0.01);
  assert.ok(Math.abs(slowMsFor(120) - 12.5) < 0.01);
  assert.equal(slowMsFor(undefined), slowMsFor(90));
  assert.equal(CENSUS.slowMs, slowMsFor(90), 'the old constant is the 90 Hz case');
});

test('a steady 72 is not slow at 72; the same frames count as slow against a fixed 90', () => {
  // 13.9 ms frames with a few of 18 ms: on time at 72 (deadline 20.8 ms), late at 90 (16.7 ms)
  const periods = [13.9, 13.9, 18, 13.9, 18, 13.9, 13.9, 18, 13.9, 30];
  const now72 = clock();
  const at72 = createCensus({ renderer: makeRenderer(), scene: makeScene(), now: now72, rate: () => ({ asked: 72, got: 72 }) });
  const g72 = second(at72, now72, periods);
  assert.equal(g72.displayHz, 72);
  assert.equal(g72.slowMs, 20.8);
  assert.equal(g72.slowFrames, 1, 'only the 30 ms frame missed a 72 Hz deadline');
  assert.equal(g72.slowTotal, 1);
  const now90 = clock();
  const at90 = createCensus({ renderer: makeRenderer(), scene: makeScene(), now: now90 });
  const g90 = second(at90, now90, periods);
  assert.equal(g90.displayHz, 90, 'no rate reader: the old 90');
  assert.equal(g90.slowFrames, 4);
});

test('?off=rate: the device own rate (got, nothing asked) sets the threshold', () => {
  const now = clock();
  const c = createCensus({ renderer: makeRenderer(), scene: makeScene(), now, rate: () => ({ supported: [72, 90, 120], asked: null, got: 120 }) });
  const g = second(c, now, [8.3, 8.3, 13, 8.3]);
  assert.equal(g.displayHz, 120);
  assert.equal(g.slowFrames, 1, 'a 13 ms frame missed a 120 Hz deadline (12.5 ms)');
});

test('a live change of rate applies from the next second, read once a second and never per frame', () => {
  const now = clock();
  let reads = 0;
  let rate = { asked: 90, got: 90 };
  const c = createCensus({ renderer: makeRenderer(), scene: makeScene(), now, rate: () => { reads++; return rate; } });
  const g1 = second(c, now, [18, 18, 18]);
  assert.equal(g1.displayHz, 90);
  assert.equal(g1.slowFrames, 3);
  const readsAfterOne = reads;
  rate = { asked: 72, got: 72 };   // the player picks 72 in the picker
  for (let i = 0; i < 50; i++) { now.add(18); c.frame(null); }
  assert.equal(reads, readsAfterOne, 'frames read no rate');
  const g2 = c.refresh();
  assert.equal(g2.displayHz, 90, 'the second that ran at the old rate is reported against it');
  const g3 = second(c, now, [18, 18, 18]);
  assert.equal(g3.displayHz, 72);
  assert.equal(g3.slowFrames, 0);
});

test('a rate reader that throws leaves 90', () => {
  const now = clock();
  const c = createCensus({ renderer: makeRenderer(), scene: makeScene(), now, rate: () => { throw new Error('x'); } });
  assert.equal(second(c, now, [11, 11]).displayHz, 90);
});

test('mountCensus reads window.__dtrhVR.rate, which engine/xr/session.js publishes', () => {
  let tick = null;
  const win = { __dtrhVR: { rate: { supported: [72, 90], asked: 72, got: 72 } }, setInterval: (fn) => { tick = fn; return 1; }, clearInterval() {} };
  const sc = makeScene();
  const m = mountCensus({ renderer: makeRenderer(), scene: sc, win, familyOff: () => false });
  tick();
  tick();
  assert.equal(win.__dtrhVR.gpu.displayHz, 72);
  assert.equal(win.__dtrhVR.gpu.slowMs, 20.8);
  win.__dtrhVR.rate = { supported: [72, 90], asked: null, got: 90 };
  tick(); tick();
  assert.equal(win.__dtrhVR.gpu.displayHz, 90);
  m.dispose();
});
