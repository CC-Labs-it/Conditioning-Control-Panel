// A resize wipes the frame (owner on his iPhone, 2026-11-30: "after unlocking the theme (picker trance) the spiral is not
// visible anymore (i see a deep blue bg)"). The spiral backdrop rests under the phone's live budget (one frame in two,
// ui/live-budget.js) and paints its still frame once, right after it changes size at the end of the palette fade. A
// resize clears a canvas whatever the freeze says, so when that one paint fell on a frozen frame the spiral stayed black
// for good. A frozen canvas that is resized paints again until the next frame.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { startLiveBudget, freezeContext, FREEZE_CALLS, watchContexts, SEAT_OFF, SEAT_HOLD } from '../ui/live-budget.js';

/** A canvas stand-in with the real shape where it matters: width and height are accessors on its prototype, and setting
 *  either clears what was painted (as a browser does). Its 2D context knows its canvas and counts what lands. */
function makeCanvasProto(raf) {
  const proto = {
    getContext(type) {
      if (type !== '2d') return null;
      if (!this._g) {
        const gp = {};
        for (const m of FREEZE_CALLS) gp[m] = function () { this.canvas.painted = true; this.paints++; };
        gp.beginPath = function () {};
        this._g = Object.assign(Object.create(gp), { canvas: this, paints: 0 });
      }
      return this._g;
    },
  };
  for (const prop of ['width', 'height']) {
    Object.defineProperty(proto, prop, {
      configurable: true, enumerable: true,
      get() { return this['_' + prop] ?? 300; },
      set(v) { this['_' + prop] = v; this.painted = false; },
    });
  }
  watchContexts(proto);
  return (extra = {}) => {
    const at = new Set();
    const c = Object.create(proto);
    Object.assign(c, { painted: false, isConnected: true, id: '', ownerDocument: { defaultView: { requestAnimationFrame: raf } },
      hasAttribute: (a) => at.has(a), setAttribute: (a) => at.add(a), removeAttribute: (a) => at.delete(a),
      getBoundingClientRect: () => ({ width: 1517, height: 1517 }), closest: () => null, ...extra });
    return c;
  };
}
function frames() {
  let queue = [];
  const raf = (fn) => { queue.push(fn); return queue.length; };
  const tick = () => { const run = queue; queue = []; for (const fn of run) fn(); };
  return { raf, tick };
}

test('a frozen canvas that is resized takes the paint after the resize, then freezes again next frame', () => {
  const { raf, tick } = frames();
  const canvas = makeCanvasProto(raf)();
  const g = canvas.getContext('2d');
  canvas.width = canvas.height = 1024;
  g.drawImage();
  assert.equal(canvas.painted, true);
  freezeContext(g, true);
  g.fillRect();
  assert.equal(g.paints, 1, 'frozen: nothing is drawn');
  // the painter changes the size (which clears the canvas) and paints its frame again, all on a frozen frame
  canvas.width = canvas.height = 768;
  assert.equal(canvas.painted, false, 'the resize cleared it');
  g.drawImage();
  assert.equal(canvas.painted, true, 'the paint after the resize lands: no blank canvas');
  assert.equal(canvas.width, 768, 'the size reads through');
  tick();
  g.drawImage();
  assert.equal(g.paints, 2, 'next frame it is frozen again');
  // thawed by the budget: a resize changes nothing about the freeze
  freezeContext(g, false);
  canvas.width = 512;
  tick();
  g.drawImage();
  assert.equal(g.paints, 3);
  for (const m of FREEZE_CALLS) assert.equal(Object.prototype.hasOwnProperty.call(g, m), false, m);
});

test('the resize guard leaves a thawed canvas alone and is put on once per canvas', () => {
  const { raf, tick } = frames();
  const canvas = makeCanvasProto(raf)();
  const g = canvas.getContext('2d');
  freezeContext(g, true); freezeContext(g, false); freezeContext(g, true);
  const own = Object.getOwnPropertyDescriptor(canvas, 'width');
  assert.ok(own && own.set, 'the setter is wrapped on the element');
  freezeContext(g, true);
  assert.equal(Object.getOwnPropertyDescriptor(canvas, 'width').set, own.set, 'wrapped once');
  freezeContext(g, false);
  canvas.height = 10;
  tick();
  g.fillRect();
  assert.equal(g.paints, 1, 'a thawed canvas paints as always');
  // a context with no canvas (or a canvas without size accessors) still freezes and thaws
  const bare = { paints: 0 };
  Object.setPrototypeOf(bare, { drawImage() { this.paints++; } });
  freezeContext(bare, true); bare.drawImage();
  freezeContext(bare, false); bare.drawImage();
  assert.equal(bare.paints, 1);
});

test('the spiral case: a resting backdrop that resizes and paints once on a frozen frame still shows its spiral', () => {
  const { raf, tick } = frames();
  const make = makeCanvasProto(raf);
  const spiral = make();
  spiral.width = spiral.height = 1024;
  const g = spiral.getContext('2d');
  g.drawImage();
  const doc = { hidden: false, getAnimations: () => [],
    querySelectorAll: (sel) => (sel === 'canvas' ? [spiral] : sel.startsWith('canvas[') && sel.includes(SEAT_HOLD) ? [spiral].filter((c) => c.hasAttribute(SEAT_HOLD)) : []) };
  const win = { setInterval: () => 1, clearInterval() {}, performance: { now: () => 0 }, requestAnimationFrame: raf, cancelAnimationFrame() {} };
  // the phone budget with one megapixel to spare: the 1024 px spiral rests, one frame in two
  const lb = startLiveBudget({ doc, win, budget: { seatMs: 1000, seatCost: 1, liveMp: 0.6, restEvery: 2, rotateS: 2, turnS: 20, anims: 0, videos: 1, videoMp: 1 } });
  assert.equal(spiral.hasAttribute('data-seat-rest'), true, 'the spiral rests');
  assert.equal(spiral.hasAttribute(SEAT_OFF), false);
  // walk to a frozen frame
  let frozen = false;
  for (let i = 0; i < 4 && !frozen; i++) { tick(); const before = g.paints; g.fillRect(); frozen = g.paints === before; }
  assert.equal(frozen, true, 'some frames are frozen');
  // the end of the palette fade on that frozen frame: back to the still size, one paint of the still frame
  spiral.width = spiral.height = 1024;
  g.drawImage();
  assert.equal(spiral.painted, true, 'the still frame is on the canvas, not a cleared black one');
  lb.stop();
});
