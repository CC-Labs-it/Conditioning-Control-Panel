import test from 'node:test';
import assert from 'node:assert/strict';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';

/* Lane B, wave 4, the owner's second pass: a flash bubble puts up a batch of 3 to 5 pictures (option flashcount),
 * larger than the old flash picture, each at its own place round the line of sight and a little tilted, drifting
 * for its short life and fading, and a click on one sends it away without reaching the tile behind; and a
 * subliminal is a word, never a picture. The vendored three.js runs the scene graph and maths only; nothing is
 * drawn, so nothing here says how any of it looks in the headset. */

const here = path.dirname(fileURLToPath(import.meta.url));
const webRoot = path.resolve(here, '..', '..');
registerHooks({
  resolve(spec, ctx, next) {
    if (spec.startsWith('/dtrh/')) return { url: pathToFileURL(path.join(webRoot, spec)).href, shortCircuit: true };
    return next(spec, ctx);
  },
});
if (!globalThis.window) { const w = new EventTarget(); Object.assign(w, { innerWidth: 1280, innerHeight: 720 }); globalThis.window = w; }
if (!globalThis.document) {
  const el = () => ({ style: { setProperty() {}, removeProperty() {} }, classList: { add() {}, remove() {}, toggle() {}, contains: () => false },
    appendChild(c) { return c; }, setAttribute() {}, addEventListener() {}, removeEventListener() {}, querySelector: () => null });
  globalThis.document = { createElement: el, documentElement: el(), body: el(), addEventListener() {}, querySelectorAll: () => [] };
}

const THREE = await import('../../dtrh/vendor/three/three.module.min.js');
const switches = await import('../../dtrh/engine/xr/switches.js');
const { COMFORT } = await import('../../dtrh/engine/xr/comfort.js');
const { createDome, ROOM } = await import('../core/state.js');
const C = await import('../air/curves.js');
const K = await import('../air/kinds.js');
const B = await import('../air/flashbatch.js');
const { mount } = await import('../air/index.js');
const { OPTIONS, OPTION_DEFAULTS } = await import('../air/effects.js');

function seeded(seed = 7) { let s = seed >>> 0; return () => { s = (s * 1664525 + 1013904223) >>> 0; return s / 4294967296; }; }
function stubCanvas(w, h) {
  const calls = { drawImage: 0 };
  const ctx = {
    font: '10px x', fillStyle: '', strokeStyle: '', globalAlpha: 1, lineWidth: 1, lineJoin: 'miter', globalCompositeOperation: 'source-over', shadowBlur: 0, shadowColor: '',
    textAlign: 'left', textBaseline: 'alphabetic', letterSpacing: '0px',
    measureText(s) { return { width: String(s).length * 6 }; },
    fillText() {}, strokeText() {}, drawImage() { calls.drawImage++; }, stroke() {}, fill() {}, clearRect() {}, fillRect() {}, strokeRect() {},
    createLinearGradient() { return { addColorStop() {} }; }, createRadialGradient() { return { addColorStop() {} }; },
    save() {}, restore() {}, beginPath() {}, moveTo() {}, lineTo() {}, arcTo() {}, arc() {}, closePath() {}, clip() {}, translate() {}, rotate() {}, scale() {},
    getImageData: () => ({ data: new Uint8ClampedArray(4) }), putImageData() {},
  };
  return { width: w, height: h, calls, getContext: () => ctx };
}
const clock = { t: 400000, now: () => clock.t };
function spyRenderer() {
  const calls = { compile: 0, initTexture: 0, compiled: [] };
  return { calls, compile(obj) { calls.compile++; calls.compiled.push(obj.name || obj.type); return new Set(); }, initTexture() { calls.initTexture++; },
    xr: { getController: () => new THREE.Group() } };
}
function fakeXr() {
  const rig = new THREE.Group();
  const head = new THREE.PerspectiveCamera(90, 1, 0.05, 100);
  head.position.set(0, ROOM.centreY, 0);
  rig.add(head);
  const subs = { start: new Set(), end: new Set(), frame: new Set() };
  const hands = { left: new THREE.Group(), right: new THREE.Group() };
  for (const s of ['left', 'right']) { hands[s].userData.tracked = false; rig.add(hands[s]); }
  const targets = [];
  return { presenting: true, rig, head, headLocked: new THREE.Group(), rigLocked: new THREE.Group(), hands, targets,
    on(ev, fn) { subs[ev].add(fn); return () => subs[ev].delete(fn); }, emit(ev, a) { for (const f of [...subs[ev]]) f(a); },
    addRayTarget(t) { targets.push(t); return () => { const i = targets.indexOf(t); if (i >= 0) targets.splice(i, 1); }; }, haptic() { return 1; } };
}
const DEG = Math.PI / 180;
const KIT_FLASH_DEG = 0.38 * 38;   // the old flash picture: xrPayload LAYOUT.flash.longVmin of the 38 degree screen
const someAspects = (r, n) => Array.from({ length: n }, () => { const k = r(); return k < 0.35 ? 0.5 + r() * 0.4 : k < 0.5 ? 1 : 1.2 + r() * 0.8; });

// ------------------------------------------------------------------ how many
test('one pop puts up 3 to 5 pictures by default, 1 to 2 when few and 5 to 7 when many, every number of the range', () => {
  assert.deepEqual([...B.COUNT_CHOICES], ['few', 'some', 'many']);
  assert.equal(B.COUNT_DEFAULT, 'some');
  assert.deepEqual(B.FLASH_COUNTS.some, [3, 5]);
  assert.deepEqual(B.FLASH_COUNTS.few, [1, 2]);
  assert.deepEqual(B.FLASH_COUNTS.many, [5, 7]);
  const r = seeded(3);
  for (const [choice, lo, hi] of [['few', 1, 2], ['some', 3, 5], ['many', 5, 7], ['nonsense', 3, 5]]) {
    const seen = new Map();
    for (let i = 0; i < 6000; i++) { const n = B.batchCount(choice, r); seen.set(n, (seen.get(n) || 0) + 1); }
    assert.deepEqual([...seen.keys()].sort(), Array.from({ length: hi - lo + 1 }, (_, i) => lo + i), choice);
    for (const [n, c] of seen) assert.ok(Math.abs(c / 6000 - 1 / (hi - lo + 1)) < 0.03, choice + ': ' + n + ' came up ' + c + ' times, evenly');
  }
  assert.equal(B.batchCount('some', () => 0), 3);
  assert.equal(B.batchCount('some', () => 0.999999), 5);
  assert.equal(B.batchCount('some', () => 1), 5, 'a rand that returns 1 still stays in range');
  assert.ok(B.BATCH.max >= 7 && B.ON_SCREEN_MS >= 3000 && B.ON_SCREEN_MS <= 5000, 'a few seconds on screen: ' + B.ON_SCREEN_MS + ' ms');
  assert.deepEqual(OPTIONS.flashcount, B.COUNT_CHOICES);
  assert.equal(OPTION_DEFAULTS.flashcount, 'some');
});

// ------------------------------------------------------------------ where
test('the layout: no two pictures on top of each other, none over the middle of the view or of the watched tile, each bigger than the old one', () => {
  let longSum = 0, longN = 0, minLong = 99, signs = new Set(), maxCover = 0;
  for (let seed = 1; seed <= 1500; seed++) {
    const r = seeded(seed * 7919);
    const n = B.batchCount('some', r);
    // every third batch a tile is watched somewhere off the line of sight: its middle is kept clear too
    const keepOuts = [[0, 0]];
    if (seed % 3 === 0) keepOuts.push([(r() - 0.5) * 30, (r() - 0.5) * 20]);
    const L = B.layoutBatch(someAspects(r, n), r, { keepOuts });
    assert.equal(L.length, n, 'never drops a picture');
    for (let i = 0; i < n; i++) {
      const p = L[i], box = B.boxOf(p), long = Math.max(p.w, p.h);
      longSum += long; longN++; minLong = Math.min(minLong, long);
      assert.ok(long > KIT_FLASH_DEG, 'seed ' + seed + ': ' + long.toFixed(1) + ' degrees, bigger than the old ' + KIT_FLASH_DEG.toFixed(1));
      for (const k of keepOuts) assert.ok(B.airToPoint(p, k) >= B.BATCH.keepOutDeg - 1e-6, 'seed ' + seed + ': ' + B.airToPoint(p, k).toFixed(2) + ' degrees clear of a middle');
      assert.ok(Math.abs(p.x) + box.hx <= B.BATCH.field.x + 1e-6 && p.y + box.hy <= B.BATCH.field.up + 1e-6 && -p.y + box.hy <= B.BATCH.field.down + 1e-6, 'inside the field');
      assert.ok(Math.abs(p.tilt) >= 3 - 1e-9 && Math.abs(p.tilt) <= 9 + 1e-9, 'a small tilt: ' + p.tilt.toFixed(1));
      signs.add(Math.sign(p.tilt));
      assert.ok(p.dist >= 1.9 && p.dist <= 2.3, 'between the spiral and the watched tile: ' + p.dist.toFixed(2) + ' m');
      if (i) { const gap = p.delayMs - L[i - 1].delayMs; assert.ok(gap >= 139 && gap <= 261, 'born ' + gap + ' ms after the one before'); }
      else assert.equal(p.delayMs, 0);
      for (let j = i + 1; j < n; j++) {
        assert.ok(B.airBetween(p, L[j]) >= B.BATCH.gapDeg - 1e-6, 'seed ' + seed + ': ' + B.airBetween(p, L[j]).toFixed(2) + ' degrees of air between two');
        assert.ok(!B.picturesOverlap(p, L[j]));
      }
    }
    maxCover = Math.max(maxCover, B.batchCover(L));
  }
  assert.equal(signs.size, 2, 'tilted either way');
  assert.ok(longSum / longN > 26, 'on average ' + (longSum / longN).toFixed(1) + ' degrees on the long side, against the old ' + KIT_FLASH_DEG.toFixed(1));
  assert.ok(minLong > 15, 'the smallest in 1500 batches: ' + minLong.toFixed(1));
  assert.ok(maxCover < 0.36, 'at most ' + maxCover.toFixed(2) + ' of a layer of overdraw while a batch is up');
  // few and many keep the same rules; with six or seven sharing the view each comes a little smaller
  for (const choice of ['few', 'many']) {
    for (let seed = 1; seed <= 400; seed++) {
      const r = seeded(seed * 104729);
      const n = B.batchCount(choice, r);
      const L = B.layoutBatch(someAspects(r, n), r);
      assert.equal(L.length, n);
      for (let i = 0; i < n; i++) {
        assert.ok(B.airToPoint(L[i], [0, 0]) >= B.BATCH.keepOutDeg - 1e-6);
        for (let j = i + 1; j < n; j++) assert.ok(B.airBetween(L[i], L[j]) >= B.BATCH.gapDeg - 1e-6, choice + ' seed ' + seed);
      }
    }
  }
  assert.ok(B.longFor(7) < B.longFor(6) && B.longFor(6) < B.longFor(5) && B.longFor(5) < B.longFor(4) && B.longFor(4) < B.longFor(3), 'the fewer share the view, the bigger each comes');
  assert.ok(B.longFor(3) > 2 * KIT_FLASH_DEG && B.longFor(5) > 1.8 * KIT_FLASH_DEG, 'three at ' + B.longFor(3).toFixed(1) + ' degrees, five at ' + B.longFor(5).toFixed(1));
  assert.deepEqual(B.layoutBatch([], seeded(1)), []);
});

// ------------------------------------------------------------------ a picture's life
test('a picture rises over 320 ms, drifts outward and round with most of the way early, comes to rest and fades by itself', () => {
  assert.ok(B.BATCH.inMs >= COMFORT.minEaseMs && B.BATCH.outMs >= COMFORT.minEaseMs && B.BATCH.dismissMs >= COMFORT.minEaseMs, 'every ease at or above the comfort floor');
  for (let seed = 1; seed <= 300; seed++) {
    const r = seeded(seed * 31337);
    const n = B.batchCount('some', r);
    const keepOuts = [[0, 0]];
    const L = B.layoutBatch(someAspects(r, n), r, { keepOuts });
    const sense = Math.sign(L[0].rot);
    for (const p of L) {
      assert.equal(Math.sign(p.rot), sense, 'the whole batch turns one way');
      assert.equal(B.pictureAt(p, 0).alpha, 0, 'born unseen');
      assert.ok(B.pictureAt(p, 160).alpha > 0.4 && B.pictureAt(p, 160).alpha < 0.6, 'half way up at 160 ms');
      assert.equal(B.pictureAt(p, 320).alpha, 1);
      assert.equal(B.pictureAt(p, B.ON_SCREEN_MS - 900).alpha, 1, 'full until the last 900 ms');
      assert.ok(B.pictureAt(p, B.ON_SCREEN_MS - 450).alpha > 0.4 && B.pictureAt(p, B.ON_SCREEN_MS - 450).alpha < 0.6);
      const end = B.pictureAt(p, B.ON_SCREEN_MS);
      assert.ok(end.done && end.alpha === 0, 'gone by itself after ' + B.ON_SCREEN_MS + ' ms');
      assert.ok(Math.abs(B.pictureAt(p, 0).scale - 0.9) < 1e-9 && B.pictureAt(p, 320).scale === 1, 'it swells in from nine tenths');
      // the drift
      let last = null, lastStep = Infinity, far = 0;
      const r0 = Math.hypot(p.x, p.y);
      for (let t = 0; t <= B.ON_SCREEN_MS; t += 100) {
        const s = B.pictureAt(p, t);
        const rr = Math.hypot(s.x, s.y);
        if (last) {
          const step = Math.hypot(s.x - last.x, s.y - last.y);
          assert.ok(rr >= Math.hypot(last.x, last.y) - 1e-9, 'outward, never back toward the middle');
          assert.ok(step <= lastStep + 1e-9, 'slowing all the way');
          assert.ok(step / 0.1 < 3.8, 'never faster than four degrees a second: ' + (step / 0.1).toFixed(2));
          lastStep = step;
        }
        far = Math.hypot(s.x - p.x, s.y - p.y);
        last = { x: s.x, y: s.y };
      }
      assert.ok(far > 0.13 * r0 && far < 0.2 * r0 + 0.5, 'it has moved ' + far.toFixed(1) + ' degrees from ' + r0.toFixed(0) + ' out');
      assert.ok(lastStep < 0.04, 'and is at rest when it fades');
      assert.ok(Math.abs(B.pictureAt(p, B.ON_SCREEN_MS - 1).tilt - p.tilt) <= 8.01, 'its tilt turns a few degrees with the batch');
    }
    // through the whole life no two ever touch, and the middle stays clear
    for (let t = 0; t <= B.ON_SCREEN_MS; t += 300) {
      const S = L.map((p) => ({ ...p, ...B.pictureAt(p, t) }));
      for (let i = 0; i < S.length; i++) {
        assert.ok(B.clearOf(S[i], [0, 0]) >= B.BATCH.keepOutDeg - 0.6, 'the middle of the view stays clear while they drift: ' + B.clearOf(S[i], [0, 0]).toFixed(2) + ' degrees at ' + t + ' ms');
        for (let j = i + 1; j < S.length; j++) assert.ok(!B.picturesOverlap(S[i], S[j]), 'seed ' + seed + ' at ' + t + ' ms');
      }
    }
  }
  assert.ok(B.driftPeakDegPerS(25) > 1.5 && B.driftPeakDegPerS(25) < 2.5 && B.driftPeakDegPerS(40) < 3.8, 'the fastest drift: ' + B.driftPeakDegPerS(25).toFixed(2) + ' degrees a second 25 degrees out');
});

test('under a reduced motion level the pictures appear and fade where they are; a clicked one is gone within 300 ms', () => {
  const r = seeded(9);
  for (const motion of ['reduced', 'off']) {
    const L = B.layoutBatch(someAspects(r, 5), r, { motion });
    for (const p of L) {
      assert.ok(p.out === 0 && p.rot === 0 && p.turn === 0, 'laid out with no drift');
      for (const t of [0, 100, 320, 1500, 3000, 3599]) {
        const s = B.pictureAt(p, t, { motion });
        assert.ok(s.x === p.x && s.y === p.y && s.tilt === p.tilt && s.scale === 1, motion + ': still, at its size, at ' + t + ' ms');
        assert.equal(s.alpha, B.pictureAt({ ...p }, t, { motion: 'full' }).alpha, 'with the same rise and fade');
      }
      assert.ok(Math.abs(p.tilt) >= 3, 'the tilt it was given stays');
    }
  }
  const L = B.layoutBatch(someAspects(r, 4), r);
  const p = L[0];
  const at = (t) => B.pictureAt(p, t, { dismissedAt: 1000 });
  assert.equal(at(999).alpha, 1);
  assert.ok(at(1150).alpha > 0.4 && at(1150).alpha < 0.6, 'half gone 150 ms after the click');
  assert.ok(at(1150).scale < 1 && at(1150).scale > 0.9, 'shrinking a little as it goes');
  assert.ok(at(1300).done && at(1300).alpha === 0, 'gone 300 ms after the click');
  assert.ok(!B.pictureAt(p, 1300).done, 'where an unclicked one would still be up');
  // clicked while it is still rising: it never pops to full first
  const early = (t) => B.pictureAt(p, t, { dismissedAt: 100 });
  let top = 0;
  for (let t = 100; t < 420; t += 10) top = Math.max(top, early(t).alpha);
  assert.ok(top < 0.35, 'a picture clicked 100 ms in never gets brighter than ' + top.toFixed(2));
});

// ------------------------------------------------------------------ the click
test('the hit test: a ray through a picture finds it at its distance, a ray past its edge or through the middle of the view does not', () => {
  const frame = { o: [0.2, 1.5, -0.1], f: [0, 0, -1], r: [1, 0, 0], u: [0, 1, 0] };
  const r = seeded(21);
  for (let seed = 0; seed < 60; seed++) {
    const L = B.layoutBatch(someAspects(r, 5), r);
    const quads = L.map((p) => B.quadOf(frame, B.pictureAt(p, 1200), p));
    const dirTo = (q, a, b) => {
      const v = [q.c[0] + a * q.r[0] + b * q.u[0] - frame.o[0], q.c[1] + a * q.r[1] + b * q.u[1] - frame.o[1], q.c[2] + a * q.r[2] + b * q.u[2] - frame.o[2]];
      const len = Math.hypot(...v);
      return v.map((x) => x / len);
    };
    for (let i = 0; i < L.length; i++) {
      const q = quads[i];
      // a picture faces where the head was, at its distance, with its tilt
      const c = [q.c[0] - frame.o[0], q.c[1] - frame.o[1], q.c[2] - frame.o[2]];
      assert.ok(Math.abs(Math.hypot(...c) - L[i].dist) < 1e-9);
      assert.ok(Math.abs(c[0] * q.r[0] + c[1] * q.r[1] + c[2] * q.r[2]) < 1e-9 && Math.abs(c[0] * q.u[0] + c[1] * q.u[1] + c[2] * q.u[2]) < 1e-9, 'square to the line from the head');
      assert.ok(Math.abs(q.r[0] * q.u[0] + q.r[1] * q.u[1] + q.r[2] * q.u[2]) < 1e-9);
      const wide = 2 * Math.atan(Math.hypot(...q.r) / L[i].dist) / DEG;
      assert.ok(Math.abs(wide - L[i].w) < 1e-6, 'as wide as the layout says: ' + wide.toFixed(2) + ' degrees');
      assert.ok(Math.abs(B.rayQuad(frame.o, dirTo(q, 0, 0), q) - L[i].dist) < 1e-9, 'its middle, at its distance');
      for (const [a, b] of [[0.97, 0.97], [-0.97, 0.97], [0.97, -0.97], [-0.97, -0.97]]) assert.ok(B.rayQuad(frame.o, dirTo(q, a, b), q) > 0, 'just inside a corner');
      for (const [a, b] of [[1.04, 0], [0, 1.04], [-1.04, 0], [0, -1.04]]) assert.equal(B.rayQuad(frame.o, dirTo(q, a, b), q), -1, 'just past an edge');
      // and no other picture is in the way of that one's middle
      for (let j = 0; j < L.length; j++) if (j !== i) assert.equal(B.rayQuad(frame.o, dirTo(q, 0, 0), quads[j]), -1);
      assert.equal(B.rayQuad(frame.o, [0, 0, -1], q), -1, 'the line of sight itself passes between them');
      assert.equal(B.rayQuad(frame.o, dirTo(q, 0, 0).map((x) => -x), q), -1, 'nothing behind the hand');
    }
  }
  // a direction as a point of the layout's plane, for the watched tile's middle
  const pt = B.planePoint(frame, [Math.sin(20 * DEG), 0, -Math.cos(20 * DEG)]);
  assert.ok(Math.abs(pt[0] - 20) < 1e-9 && Math.abs(pt[1]) < 1e-9);
  assert.equal(B.planePoint(frame, [0, 0, 1]), null, 'a tile behind him is no keep-out');
});

// ------------------------------------------------------------------ the picture itself, no bars
function greyFrame(w, h, inner) {
  // a busy picture (a hash of the place, 40..220) inside `inner` = [x0, y0, x1, y1] as shares of the frame; black outside
  const lum = new Uint8Array(w * h);
  for (let y = 0; y < h; y++) for (let x = 0; x < w; x++) {
    const inside = x >= inner[0] * w && x < inner[2] * w && y >= inner[1] * h && y < inner[3] * h;
    const n = Math.sin(x * 12.9898 + y * 78.233) * 43758.5453;
    lum[y * w + x] = inside ? 40 + Math.floor((n - Math.floor(n)) * 180) : 3;
  }
  return lum;
}
const near = (a, b, tol) => Math.abs(a - b) <= tol;

test('a picture is shown without its own bars or backing: letterbox, pillarbox and a card on black are cut to the picture, a plain picture is left whole', () => {
  const W = 160, H = 90;
  // letterboxed: a fifth of the frame black above and below
  let win = B.innerWindow(greyFrame(W, H, [0, 0.2, 1, 0.8]), W, H);
  assert.ok(win, 'found');
  assert.ok(win.x === 0 && win.w === 1, 'the full width kept');
  assert.ok(near(win.y, 0.2, 0.03) && near(win.h, 0.6, 0.05) && win.y >= 0.2 && win.y + win.h <= 0.8, 'the bars above and below gone, with nothing of them left: ' + JSON.stringify(win));
  // a tall picture padded out to a wide frame
  win = B.innerWindow(greyFrame(W, H, [0.3, 0, 0.7, 1]), W, H);
  assert.ok(win && near(win.x, 0.3, 0.02) && near(win.w, 0.4, 0.03) && win.y === 0 && win.h === 1, 'the bars at the sides gone: ' + JSON.stringify(win));
  // a card on black that is not centred: the feed's matched-padding test does not look for this, the backing test does
  const card = greyFrame(W, 160, [0.1, 0, 0.74, 0.7]);
  win = B.innerWindow(card, W, 160);
  assert.ok(win && near(win.x, 0.1, 0.02) && near(win.x + win.w, 0.74, 0.02) && win.y === 0 && near(win.h, 0.7, 0.02), 'cut to the card: ' + JSON.stringify(win));
  assert.ok(win.x >= 0.1 && win.x + win.w <= 0.74 && win.h <= 0.7, 'with no black left on a cut side');
  const d = B.darkMargins(card, W, 160);
  assert.deepEqual([d.x0, d.y0, d.x1, d.y1], [16, 0, 119, 112]);
  // nothing to cut
  assert.equal(B.innerWindow(greyFrame(W, H, [0, 0, 1, 1]), W, H), null, 'a picture that fills its frame is left whole');
  assert.equal(B.darkMargins(greyFrame(W, H, [0, 0, 1, 1]), W, H), null);
  assert.equal(B.innerWindow(greyFrame(W, H, [0, 0, 0, 0]), W, H), null, 'a black frame is not cut down to nothing');
  assert.equal(B.darkMargins(greyFrame(W, 100, [0, 0.01, 1, 1]), W, 100), null, 'a hairline of black is left alone');
  assert.equal(B.innerWindow(null, W, H), null);
  // a dark picture with something in it at the edges keeps its edges
  const dim = greyFrame(W, H, [0, 0, 1, 1]).map((v, i) => (i % W < 20 ? (i % 7 === 0 ? 60 : 4) : v));
  assert.equal(B.darkMargins(dim, W, H), null, 'a dark side with detail in it is picture, not backing');
  // where the picture is drawn from: the window, cut about its middle to the quad's shape, never squeezed
  assert.deepEqual(B.sourceRect(1000, 500, null, 2), [0, 0, 1000, 500]);
  assert.deepEqual(B.sourceRect(1000, 500, { x: 0, y: 0.2, w: 1, h: 0.6 }, 1000 / 300), [0, 100, 1000, 300]);
  assert.deepEqual(B.sourceRect(1000, 500, { x: 0, y: 0.2, w: 1, h: 0.6 }, 2), [200, 100, 600, 300], 'too wide for the layout: its ends are left out');
  assert.deepEqual(B.sourceRect(400, 1200, null, 0.5), [0, 200, 400, 800], 'too tall: its top and bottom are left out');
  assert.ok(B.BATCH.featherShare > 0 && B.BATCH.featherShare <= 0.04, 'a very slight soft edge: ' + B.BATCH.featherShare + ' of the short side');
});

test('the batch reads each picture once, lays it out at the shape of the picture inside its bars and draws only that part', () => {
  // a canvas that answers with a real letterboxed frame when the batch asks for the small grey copy
  const draws = [];
  const canvasOf = (w, h) => {
    const c = { width: w, height: h };
    const ctx = { clearRect() {}, drawImage(...a) { draws.push({ on: c.width, args: a }); },
      getImageData(x, y, gw, gh) {
        if (gw === B.BATCH.cellPx) return { data: new Uint8ClampedArray(gw * gh * 4) };
        const lum = greyFrame(gw, gh, [0, 0.25, 1, 0.75]), px = new Uint8ClampedArray(gw * gh * 4);
        for (let i = 0; i < lum.length; i++) { px[i * 4] = px[i * 4 + 1] = px[i * 4 + 2] = lum[i]; px[i * 4 + 3] = 255; }
        return { data: px };
      } };
    c.getContext = () => ctx;
    return c;
  };
  const xr = fakeXr();
  const scene = new THREE.Scene();
  scene.add(xr.rig);
  const fb = B.createFlashBatch({ THREE, renderer: spyRenderer(), xr, createCanvas: canvasOf, now: clock.now, rand: seeded(8), allow: () => true });
  fb.warm(scene);
  const img = { naturalWidth: 1200, naturalHeight: 1600 };   // a tall frame holding a 3:2 picture between two bars
  const ready = fb.prepare(img);
  assert.equal(ready.img, img);
  assert.ok(ready.win && near(ready.win.y, 0.25, 0.02) && near(ready.win.h, 0.5, 0.03), 'the bars found: ' + JSON.stringify(ready.win));
  assert.ok(near(ready.aspect, 1.5, 0.1), 'the picture inside is half as wide again as it is tall, where its frame is taller than wide: ' + ready.aspect.toFixed(2));
  assert.equal(fb.prepare(ready), ready, 'read once: a picture already read is handed back as it is');
  assert.deepEqual([fb.stats().read, fb.stats().cropped], [1, 1]);
  draws.length = 0;
  assert.equal(fb.show([ready, ready, ready]), 3);
  assert.equal(fb.stats().read, 1, 'show does no reading of its own for pictures read as they arrived');
  for (let i = 0; i < 120; i++) { clock.t += 1000 / 90; scene.updateMatrixWorld(true); fb.tick(1); }
  const live = fb.slots.filter((s) => s.live);
  assert.equal(live.length, 3);
  for (const s of live) assert.ok(near(s.p.w / s.p.h, ready.aspect, 1e-6), 'the quad takes the picture\'s own shape, not the frame\'s');
  const onLayer = draws.filter((d) => d.on === B.BATCH.cellPx);
  assert.equal(onLayer.length, 3);
  for (const d of onLayer) {
    const [im, sx, sy, sw, sh, dx, dy, dw, dh] = d.args;
    assert.equal(im, img);
    assert.ok(near(sx, 0, 1e-6) && near(sw, 1200, 1e-6) && near(sy, ready.win.y * 1600, 1e-6) && near(sh, ready.win.h * 1600, 1e-6), 'only the picture between the bars is drawn: ' + [sx, sy, sw, sh].map((n) => Math.round(n)));
    assert.deepEqual([dx, dy, dw, dh], [0, 0, B.BATCH.cellPx, B.BATCH.cellPx], 'filling the layer, so no bar and no backing reaches the quad');
  }
  // a bare picture handed to show() is read there
  assert.equal(fb.show([{ naturalWidth: 800, naturalHeight: 800 }]), 1);
  assert.deepEqual([fb.stats().read, fb.stats().cropped], [2, 2]);
  fb.dispose();
});

// ------------------------------------------------------------------ the batch itself
function batch(over = {}) {
  const xr = fakeXr();
  const scene = new THREE.Scene();
  scene.add(xr.rig);
  const renderer = spyRenderer();
  const gone = [];
  const fb = B.createFlashBatch({ THREE, renderer, xr, createCanvas: stubCanvas, now: clock.now, rand: seeded(over.seed || 4), allow: over.allow || (() => true),
    motion: over.motion || (() => 'full'), onDismiss: (e) => gone.push({ point: e.point.clone(), hand: e.hand, slot: e.slot }) });
  fb.warm(scene);
  const run = (sec, each = null, mul = 1) => { const n = Math.round(sec * 90); for (let i = 0; i < n; i++) { clock.t += 1000 / 90; scene.updateMatrixWorld(true); fb.tick(mul); if (each) each(i); } };
  const img = (w, h) => ({ naturalWidth: w, naturalHeight: h });
  const five = [img(800, 600), img(600, 900), img(1000, 1000), img(1280, 720), img(500, 900)];
  return { xr, scene, renderer, fb, run, gone, five, img };
}
const livePics = (fb) => fb.slots.filter((s) => s.live && s.alpha > 0);

test('a batch: one draw, a layer written a frame, the pictures born one after another, fixed in the room, gone after their time', () => {
  const { fb, run, five, xr, renderer } = batch();
  assert.equal(renderer.calls.initTexture, 1, 'the array of pictures is uploaded once, at mount');
  assert.ok(renderer.calls.compiled.includes('dome-flash-batch'), 'and its program compiled');
  assert.equal(fb.mesh.visible, false, 'nothing is drawn while no batch is up');
  assert.equal(fb.texture.image.depth, B.BATCH.max);
  xr.head.rotation.set(-8 * DEG, 30 * DEG, 0, 'YXZ');
  xr.head.updateMatrix();
  assert.equal(fb.show(five), 5);
  let lastUploads = fb.stats().uploads, lastDrawn = 0;
  const births = [];
  run(1.6, (i) => {
    const st = fb.stats();
    assert.ok(st.uploads - lastUploads <= 1, 'never more than one picture written in a frame');
    lastUploads = st.uploads;
    if (st.drawn > lastDrawn) { births.push(i); lastDrawn = st.drawn; }
  });
  assert.equal(fb.stats().uploads, 5);
  assert.equal(births.length, 5, 'five births, one at a time');
  for (let i = 1; i < births.length; i++) assert.ok(births[i] - births[i - 1] >= 12 && births[i] - births[i - 1] <= 25, 'about 140 to 260 ms apart: ' + (births[i] - births[i - 1]) + ' frames');
  assert.equal(fb.mesh.geometry.instanceCount, 5);
  assert.equal(fb.trianglesPerEye(), 10, 'two triangles a picture');
  assert.ok(fb.mesh.visible && fb.mesh.parent === xr.rig, 'one mesh in the rig: one draw call for the whole batch');
  assert.ok(fb.mesh.material.depthTest === false && fb.mesh.material.transparent === true);
  assert.ok(fb.mesh.renderOrder > 8 && fb.mesh.renderOrder < 15, 'over the spiral, under the subliminal word');
  // fixed in the room where he looked: turning the head away does not move them
  const before = fb.slots.filter((s) => s.live).map((s) => s.quad.c.slice());
  const f = new THREE.Vector3(0, 0, -1).applyQuaternion(xr.head.quaternion);
  for (const c of before) {
    const d = new THREE.Vector3(c[0], c[1], c[2]).sub(xr.head.position).normalize();
    const off = Math.acos(d.dot(f)) / DEG;
    assert.ok(off > 8 && off < 50, 'round the line of sight, ' + off.toFixed(0) + ' degrees out');
  }
  xr.head.rotation.set(0, -80 * DEG, 0, 'YXZ');
  run(1.4);
  const after = fb.slots.filter((s) => s.live).map((s) => s.quad.c.slice());
  for (let i = 0; i < before.length; i++) {
    const moved = Math.hypot(after[i][0] - before[i][0], after[i][1] - before[i][1], after[i][2] - before[i][2]);
    assert.ok(moved > 0.002 && moved < 0.16, 'only its own slow drift: ' + (moved * 100).toFixed(1) + ' cm in 1.4 s');
  }
  run(2.2);
  assert.ok(!fb.live() && !fb.mesh.visible && fb.mesh.geometry.instanceCount === 0, 'all gone by themselves');
  assert.equal(fb.stats().shown, 5);
  fb.dispose();
  assert.equal(fb.mesh.parent, null);
});

test('a click on a picture sends that one away, claims the press, and tells the page where; a press on empty air is not ours', () => {
  const { fb, run, five, xr, gone } = batch();
  assert.equal(fb.show(five), 5);
  run(1.5);
  const target = fb.slots.filter((s) => s.live)[2];
  // the session's cast: a ray from a hand at the hip through that picture's middle
  const hand = new THREE.Vector3(0.25, 1.1, -0.2);
  const to = new THREE.Vector3(...target.quad.c);
  const raycaster = new THREE.Raycaster(hand, to.clone().sub(hand).normalize());
  const hits = [];
  fb.mesh.raycast(raycaster, hits);
  assert.equal(hits.length, 1);
  assert.equal(hits[0].object, fb.mesh);
  assert.equal(hits[0].instanceId, target.i);
  assert.ok(Math.abs(hits[0].distance - hand.distanceTo(to)) < 1e-6, 'at the picture: ' + hits[0].distance.toFixed(2) + ' m along the ray, nearer than any tile');
  assert.ok(hits[0].distance < 3, 'nearer than the watched tile at 3 m, so the session hands the press here first');
  assert.equal(fb.onRay({ phase: 'hover', point: hits[0].point, hand: 'right' }), false, 'hovering does nothing');
  assert.equal(fb.stats().dismissed, 0);
  assert.equal(fb.onRay({ phase: 'down', point: hits[0].point, hand: 'right' }), true, 'the press is claimed');
  assert.equal(fb.stats().dismissed, 1);
  assert.equal(gone.length, 1);
  assert.ok(gone[0].hand === 'right' && gone[0].slot === target.i && gone[0].point.distanceTo(to) < 1e-6, 'the page is told where and which hand');
  // a second press while it leaves is still ours, and counts once
  assert.equal(fb.onRay({ phase: 'down', point: hits[0].point, hand: 'right' }), true);
  assert.equal(fb.stats().dismissed, 1);
  run(0.15);
  assert.ok(target.alpha > 0.2 && target.alpha < 0.8, 'on its quick way out: ' + target.alpha.toFixed(2));
  run(0.2);
  assert.ok(!target.live, 'gone 300 ms after the click');
  assert.equal(fb.slots.filter((s) => s.live).length, 4, 'the other four stay');
  assert.equal(fb.mesh.geometry.instanceCount, 4);
  // a ray down the line of sight (at the watched tile's middle) passes between the pictures: not ours
  const mid = new THREE.Raycaster(xr.head.position.clone(), new THREE.Vector3(0, 0, -1));
  const none = [];
  fb.mesh.raycast(mid, none);
  assert.equal(none.length, 0, 'the tile behind the middle keeps its press');
  assert.equal(fb.onRay({ phase: 'down', point: new THREE.Vector3(0, ROOM.centreY, -2), hand: 'left' }), false);
  // gone pictures cannot be hit
  run(3.5);
  const late = [];
  fb.mesh.raycast(raycaster, late);
  assert.equal(late.length, 0);
  fb.dispose();
});

test('the comfort guard decides the batch, the cap dims it, a new batch sends the old one away, and reduced motion holds it still', () => {
  const refuse = batch({ allow: () => false });
  assert.equal(refuse.fb.show(refuse.five), 0, 'a refused batch does not show');
  refuse.run(1);
  assert.ok(!refuse.fb.live() && refuse.fb.stats().refused === 1 && refuse.fb.stats().uploads === 0);
  refuse.fb.dispose();
  // the guard is asked once, with the share of the view the batch covers
  const asked = [];
  const a = batch({ allow: (share, t) => { asked.push([share, t]); return true; } });
  a.fb.show(a.five);
  assert.equal(asked.length, 1);
  assert.ok(asked[0][0] > 0.12 && asked[0][0] < 0.34 && asked[0][1] === clock.t, 'five pictures cover ' + asked[0][0].toFixed(2) + ' of the view');
  assert.ok(asked[0][0] > COMFORT.largeArea || asked[0][0] <= COMFORT.largeArea, 'whatever the guard calls large');
  // the pictures' cap and the dome's quiet
  a.run(1.6, null, 0.5);
  assert.ok(livePics(a.fb).every((s) => Math.abs(s.alpha - 0.5) < 1e-6), 'half under a cap of half');
  a.run(0.1, null, 0);
  assert.ok(a.fb.slots.filter((s) => s.live).every((s) => s.alpha === 0), 'nothing once the dome is quiet');
  a.run(0.1, null, 1);
  // a second pop while the first is up: the old pictures leave with the quick out, the new ones take their layers
  const old = a.fb.slots.filter((s) => s.live).map((s) => s.p);
  assert.equal(a.fb.show([a.img(640, 480), a.img(480, 640), a.img(640, 640)]), 3);
  a.run(0.4);
  assert.ok(a.fb.slots.filter((s) => s.live).every((s) => !old.includes(s.p)), 'the first batch is gone 400 ms later');
  a.run(1);
  assert.equal(a.fb.slots.filter((s) => s.live).length, 3);
  assert.equal(a.fb.stats().batches, 2);
  a.fb.dispose();
  // nothing to show
  const e = batch();
  assert.equal(e.fb.show([]), 0);
  assert.equal(e.fb.show([null, undefined]), 0);
  // more than fit: the batch takes what it has layers for
  assert.equal(e.fb.show(Array.from({ length: 9 }, () => e.img(640, 480))), B.BATCH.max);
  e.fb.dispose();
  // reduced motion: appear and fade with no drift and no swell
  const red = batch({ motion: () => 'reduced' });
  red.fb.show(red.five);
  red.run(1.5);
  const c0 = red.fb.slots.filter((s) => s.live).map((s) => [...s.quad.c, ...s.quad.r]);
  red.run(1);
  const c1 = red.fb.slots.filter((s) => s.live).map((s) => [...s.quad.c, ...s.quad.r]);
  assert.deepEqual(c1, c0, 'still');
  assert.equal(red.fb.stats().motion, 'reduced');
  red.run(2.4);
  assert.ok(!red.fb.live());
  red.fb.dispose();
});

// ------------------------------------------------------------------ through the door
async function mounted(search = '', { stills = true } = {}) {
  switches._reset(search);
  const scene = new THREE.Scene();
  const world = new THREE.Group();
  scene.add(world);
  const xr = fakeXr();
  scene.add(xr.rig);
  const dome = createDome();
  const renderer = spyRenderer();
  let n = 0;
  const asked = [], out = new Set();
  const media = { asked, out, async pick({ kind, count = 1 }) { asked.push([kind, count]); if (!stills) return [];
    return Array.from({ length: count }, () => { const it = { id: 'm' + (n++), kind, url: 'https://ccp.assets/x/' + n + '.png', remote: false }; out.add(it.id); return it; }); },
    release(id) { out.delete(id); } };
  const img = { naturalWidth: 800, naturalHeight: 600, width: 800, height: 600 };
  const air = await mount({ THREE, renderer, scene, world, xr, dome, media, rand: seeded(5), wordsRoute: false,
    effectsOptions: { createCanvas: stubCanvas, loadImage: (u, d) => d(img), fieldFactory: () => ({ render() {} }), now: clock.now,
      bubbleOptions: { createCanvas: stubCanvas, loadImage: (u, d) => d(img) } } });
  const run = (sec) => { const k = Math.round(sec * 90); for (let i = 0; i < k; i++) { clock.t += 1000 / 90; scene.updateMatrixWorld(true); xr.emit('frame', 1 / 90); } };
  const settle = async () => { for (let i = 0; i < 6; i++) await new Promise((r) => setTimeout(r, 0)); };
  return { air, fx: air.api.parts.effects, dome, xr, world, renderer, run, settle, media };
}

test('mounted: a flash pop puts up 3 to 5 pictures, flashcount changes the range, and a click is heard as a pop at the picture with no payload', async () => {
  const s = await mounted('?off=bubbles');
  const { fx } = s;
  const opts = Object.fromEntries(switches.listOptions().map((o) => [o.name, o]));
  assert.deepEqual(opts.flashcount.choices, ['few', 'some', 'many']);
  assert.equal(opts.flashcount.value, 'some');
  assert.equal(s.xr.targets.length, 1, 'the flash pictures are a ray target of the session');
  assert.equal(s.xr.targets[0].object3D, fx.batch.mesh);
  s.run(1.5);
  const counts = { some: new Set(), few: new Set(), many: new Set() };
  for (const choice of ['some', 'few', 'many']) {
    switches.setOption('flashcount', choice);
    for (let i = 0; i < 14; i++) {
      s.media.asked.length = 0;
      assert.equal(s.air.api.fire('flash'), 'flash');
      await s.settle();
      assert.equal(s.media.asked.length, 1, 'one ask of the pool for the whole batch');
      assert.equal(s.media.asked[0][0], 'still');
      counts[choice].add(s.media.asked[0][1]);
      s.run(2.2);
      assert.equal(fx.batch.slots.filter((x) => x.live).length, s.media.asked[0][1], 'as many pictures up as were asked for');
      s.run(3);
      assert.ok(!fx.batch.live());
    }
  }
  assert.deepEqual([...counts.some].sort(), [3, 4, 5]);
  assert.deepEqual([...counts.few].sort(), [1, 2]);
  assert.deepEqual([...counts.many].sort(), [5, 6, 7]);
  switches.setOption('flashcount', 'some');
  // the click
  const heard = [];
  s.dome.on('pop', (d) => heard.push(d));
  s.air.api.fire('flash');
  await s.settle();
  s.run(1.6);
  const pic = fx.batch.slots.find((x) => x.live);
  const point = new THREE.Vector3(...pic.quad.c);   // the rig sits at the scene's origin here: rig space is world space
  assert.equal(s.xr.targets[0].onRay({ phase: 'down', point, hand: 'left' }), true, 'claimed: the session stops there and the tile behind is not pinned');
  assert.equal(heard.length, 1);
  assert.deepEqual({ by: heard[0].by, payload: heard[0].payload, shown: heard[0].shown, hand: heard[0].hand }, { by: 'dismiss', payload: null, shown: null, hand: 'left' });
  assert.ok(Math.hypot(heard[0].point.x - point.x, heard[0].point.y - point.y, heard[0].point.z - point.z) < 1e-6, 'at the picture, in the world group');
  assert.equal(s.dome.focus, null, 'and nothing was watched or pinned by it');
  assert.equal(s.air.api.stats().effects.batch.dismissed, 1);
  assert.equal(s.air.api.stats().pops.at(-1).by, 'dismiss');
  // the surfacing takes the pictures down with everything else, and no batch starts after it
  s.dome.surface();
  s.run(3.5);
  assert.ok(fx.batch.slots.every((x) => !x.live || x.alpha < 0.02), 'quiet');
  assert.equal(s.air.api.fire('flash'), null);
  s.air.dispose();
  assert.equal(s.xr.targets.length, 0, 'the ray target is handed back');
  assert.equal(s.media.out.size, 0, 'and every picture');
});

test('mounted: a watched tile off the line of sight keeps its middle clear, and with no picture to be had the pop lands as a word', async () => {
  const s = await mounted('?off=bubbles');
  const { fx } = s;
  // he looks straight ahead while the tile he watched sits 20 degrees to the right and 6 up
  const dir = new THREE.Vector3(Math.sin(20 * DEG) * Math.cos(6 * DEG), Math.sin(6 * DEG), -Math.cos(20 * DEG) * Math.cos(6 * DEG));
  s.dome.setFocus({ id: 't1', kind: 'video', dir: { x: dir.x, y: dir.y, z: dir.z }, distance: 3, pinned: false, media: null });
  s.run(1.5);
  for (let i = 0; i < 10; i++) {
    s.air.api.fire('flash');
    await s.settle();
    s.run(1.8);
    const ray = new THREE.Raycaster(s.xr.head.position.clone(), dir.clone());
    const hits = [];
    fx.batch.mesh.raycast(ray, hits);
    assert.equal(hits.length, 0, 'batch ' + i + ': no picture over the watched tile\'s middle');
    const mid = [];
    fx.batch.mesh.raycast(new THREE.Raycaster(s.xr.head.position.clone(), new THREE.Vector3(0, 0, -1)), mid);
    assert.equal(mid.length, 0, 'nor over the middle of the view');
    s.run(3.2);
  }
  s.air.dispose();
  // an empty pool
  const e = await mounted('?off=bubbles', { stills: false });
  e.run(1.5);
  const words = e.fx.sub.stats().words;
  assert.equal(e.air.api.fire('flash'), 'flash');
  await e.settle();
  e.run(0.5);
  assert.equal(e.fx.sub.stats().words, words + 1, 'the pop still lands, as a word');
  assert.equal(e.air.api.stats().effects.refused.picture, 1);
  assert.ok(!e.fx.batch.live());
  e.air.dispose();
});

// ------------------------------------------------------------------ subliminals are words
test('no bubble is dealt a picture subliminal, none wears a face that promises one, and the old name fires a word', async () => {
  assert.deepEqual([...C.PAYLOADS], ['flash', 'subword', 'spiral', 'pink', 'melt', 'glitch', 'gifwash']);
  assert.equal(K.KIND_LOOKS.subpic, undefined);
  assert.equal(K.cellOf('subpic'), -1);
  assert.equal(K.KIND_LOOKS.subword.variant, 'subliminal');
  assert.equal(C.payloadWeights(0.25).subpic, undefined);
  const r = seeded(17);
  for (const d of [0.25, 0.6, 1]) for (let i = 0; i < 5000; i++) assert.notEqual(C.pickPayload(d, r, false), 'subpic');
  const s = await mounted('?off=bubbles');
  s.run(1.5);
  const heard = [];
  s.dome.on('subliminal', (d) => heard.push(d));
  s.media.asked.length = 0;
  assert.equal(s.air.api.fire('subpic'), 'subword');
  assert.equal(s.air.api.fire('nonsense'), 'subword');
  await s.settle();
  s.run(0.3);
  assert.equal(s.media.asked.length, 0, 'no picture is fetched for a subliminal');
  assert.ok(heard.length >= 1 && heard.every((d) => d.kind === 'word'), 'the page hears a word, where its snap plays');
  assert.equal(typeof s.fx.sub.showPicture, 'undefined');
  assert.ok(!s.air.api.payloads.includes('subpic'));
  s.air.dispose();
});
