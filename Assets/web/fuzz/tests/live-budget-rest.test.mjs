// Resting canvases follow the painter (owner call 2026-11-30, handoff-1130/tc-beta-perf): the phone's live budget used
// to freeze a resting canvas on every other frame by the frame's parity, so a painter at 30 a second on a 60 Hz screen
// got all its paints through or none (the palette fade at a theme pick stood still, then jumped to its end colour).
// Now a paint that lands closes the gate until the painter has lost one, so every painter at any rate gets about half
// its paints through and never none, and a painter at full rate keeps the old saving.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { restStep, restGate, REST_HOLD_MAX, startLiveBudget, FREEZE_CALLS, watchContexts, SEAT_OFF } from '../ui/live-budget.js';

/** Runs a painter that paints on frames where wants(frame) is true through one gate; returns [attempts, landed]. */
function run(wants, { frames = 240, phase = 0, every = 2 } = {}) {
  const st = restGate(phase, every);
  let attempts = 0, landed = 0;
  for (let f = 0; f < frames; f++) {
    if (wants(f)) {
      attempts++;
      // a paint is a few calls, all in one frame
      for (let k = 0; k < 3; k++) { if (st.closed) st.drop++; else st.land++; }
      if (!st.closed) landed++;
    }
    restStep(st, every);
  }
  return [attempts, landed];
}
const near = (landed, attempts, share = 0.5, slack = 0.1) => Math.abs(landed / attempts - share) <= slack;

test('a 60 fps painter on a 60 Hz screen gets one paint in two through, on either phase (the old saving)', () => {
  for (const phase of [0, 1]) {
    const [a, l] = run(() => true, { phase });
    assert.equal(a, 240);
    assert.ok(near(l, a, 0.5, 0.01), `phase ${phase}: ${l} of ${a}`);
  }
});

test('a 30 fps painter on a 60 Hz screen gets about half its paints through on every parity and phase, never none', () => {
  for (const parity of [0, 1]) {
    for (const phase of [0, 1]) {
      const [a, l] = run((f) => f % 2 === parity, { phase });
      assert.equal(a, 120);
      assert.ok(l > 0, `parity ${parity} phase ${phase}: some paints land`);
      assert.ok(near(l, a), `parity ${parity} phase ${phase}: ${l} of ${a}`);
    }
  }
});

test('the old parity rule, for the record: a 30 fps painter on the wrong parity lost every paint', () => {
  const old = (frame, phase) => (frame + phase) % 2 === 0;
  const lands = (parity) => [...Array(120).keys()].filter((f) => f % 2 === parity && old(f, 1)).length;
  assert.deepEqual([lands(0), lands(1)], [0, 60]);
});

test('painters at 20, 15 and an uneven 2,3,2,3 beat also get about half through', () => {
  const beat = new Set(); for (let f = 0, i = 0; f < 600; f += i++ % 2 ? 3 : 2) beat.add(f);
  for (const [name, wants] of [['20 fps', (f) => f % 3 === 0], ['15 fps', (f) => f % 4 === 0], ['2,3 beat', (f) => beat.has(f)]]) {
    for (const phase of [0, 1]) {
      const [a, l] = run(wants, { frames: 600, phase });
      assert.ok(l > 0 && near(l, a, 0.5, 0.12), `${name} phase ${phase}: ${l} of ${a}`);
    }
  }
});

test('a painter that paints now and then is never kept waiting past the hold', () => {
  // one paint every 10 frames: longer apart than the hold, so each one lands
  const [a, l] = run((f) => f % 10 === 0, { frames: 400 });
  assert.equal(l, a);
  assert.equal(REST_HOLD_MAX, 4);
  // two paints close together: the second is dropped, the third (after the hold) lands
  const st = restGate(0, 2);
  const paint = () => { if (st.closed) { st.drop++; return false; } st.land++; return true; };
  const got = [];
  for (let f = 0; f < 8; f++) { got.push(f === 0 || f === 2 || f === 7 ? paint() : null); restStep(st, 2); }
  assert.deepEqual(got.filter((x) => x !== null), [true, false, true]);
});

test('restEvery 1: nothing rests, every paint lands', () => {
  const [a, l] = run(() => true, { every: 1, phase: 1 });
  assert.equal(l, a);
});

/* Through the live budget itself, with a canvas stand-in whose context counts what lands. */
function makeCanvasProto(raf) {
  const proto = {
    getContext(type) {
      if (type !== '2d') return null;
      if (!this._g) {
        const gp = {};
        for (const m of FREEZE_CALLS) gp[m] = function () { this.calls++; if (m === 'drawImage') this.paints++; };
        this._g = Object.assign(Object.create(gp), { canvas: this, paints: 0, calls: 0 });
      }
      return this._g;
    },
  };
  for (const prop of ['width', 'height']) {
    Object.defineProperty(proto, prop, { configurable: true, enumerable: true, get() { return this['_' + prop] ?? 300; }, set(v) { this['_' + prop] = v; } });
  }
  watchContexts(proto);
  return () => {
    const at = new Set();
    const c = Object.create(proto);
    Object.assign(c, { isConnected: true, id: '', ownerDocument: { defaultView: { requestAnimationFrame: raf } },
      hasAttribute: (a) => at.has(a), setAttribute: (a) => at.add(a), removeAttribute: (a) => at.delete(a),
      getBoundingClientRect: () => ({ width: 1517, height: 1517 }), closest: () => null });
    return c;
  };
}

test('in the page budget: a resting spiral painted at 30 and one painted at 60 both get about half through', () => {
  for (const parity of [0, 1]) {
    let queue = [];
    const raf = (fn) => { queue.push(fn); return queue.length; };
    const tick = () => { const run2 = queue; queue = []; for (const fn of run2) fn(); };
    const make = makeCanvasProto(raf);
    const s30 = make(), s60 = make();
    s30.width = s30.height = 1024; s60.width = s60.height = 1024;
    const g30 = s30.getContext('2d'), g60 = s60.getContext('2d');
    const doc = { hidden: false, getAnimations: () => [], querySelectorAll: (sel) => (sel === 'canvas' ? [s30, s60] : []) };
    const win = { setInterval: () => 1, clearInterval() {}, performance: { now: () => 0 }, requestAnimationFrame: raf, cancelAnimationFrame() {} };
    const lb = startLiveBudget({ doc, win, budget: { seatMs: 1000, seatCost: 1, liveMp: 1.2, restEvery: 2, rotateS: 2, turnS: 20, anims: 0, videos: 1, videoMp: 1 } });
    assert.equal(s30.hasAttribute('data-seat-rest') && s60.hasAttribute('data-seat-rest'), true, 'both rest');
    assert.equal(s30.hasAttribute(SEAT_OFF) || s60.hasAttribute(SEAT_OFF), false);
    let a30 = 0, a60 = 0;
    for (let f = 0; f < 240; f++) {
      tick();
      if (f % 2 === parity) { a30++; g30.clearRect(); g30.drawImage(); }
      a60++; g60.clearRect(); g60.drawImage();
    }
    assert.ok(g30.paints > 0 && near(g30.paints, a30), `30 fps, parity ${parity}: ${g30.paints} of ${a30}`);
    assert.ok(near(g60.paints, a60, 0.5, 0.02), `60 fps: ${g60.paints} of ${a60}`);
    assert.equal(g30.calls, g30.paints * 2, 'a paint is never cut in half');
    lb.stop();
    for (const m of FREEZE_CALLS) assert.equal(Object.prototype.hasOwnProperty.call(g30, m), false, 'stop takes the gate off: ' + m);
    const before = g30.paints;
    for (let f = 0; f < 4; f++) { tick(); g30.drawImage(); }
    assert.equal(g30.paints, before + 4, 'off the budget every paint lands again');
  }
});
