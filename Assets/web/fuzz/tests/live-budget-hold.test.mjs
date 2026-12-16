// Held canvases (follow-up of fix round five): a prop the cockpit shows whole keeps its last painted frame when its
// canvas loses its seat, and stops being repainted; canvases anywhere else are hidden as before.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { startLiveBudget, planSeats, CLASS, SEAT_OFF, SEAT_HOLD, holdsFrame, touchRank, freezeContext, FREEZE_CALLS,
  watchContexts, contextKindOf, LIVE_BUDGET_CSS } from '../ui/live-budget.js';

/** A 2D context stand-in whose drawing calls count paints, its methods on a prototype like the real one. */
function fakeCtx() {
  const proto = {};
  const ctx = Object.create(proto);
  ctx.paints = 0;
  for (const m of FREEZE_CALLS) proto[m] = function () { this.paints++; };
  proto.beginPath = function () {};
  return ctx;
}
/** A canvas proto with getContext, watched the way the page's HTMLCanvasElement.prototype is. */
const canvasProto = { getContext(type) { if (!this._g) this._g = { type, g: type === '2d' ? fakeCtx() : { gl: true } }; return this._g.type === type ? this._g.g : null; } };
watchContexts(canvasProto);

/** A canvas inside a dock object in a cockpit state (or on the page: state null). */
function canvasIn(state, kind = '2d') {
  const at = new Set();
  const dk = state ? { dataset: { phoneState: state, fzOwner: 'toy_' + state } } : null;
  const c = Object.create(canvasProto);
  Object.assign(c, { isConnected: true, id: '', hasAttribute: (a) => at.has(a), setAttribute: (a) => at.add(a), removeAttribute: (a) => at.delete(a),
    getBoundingClientRect: () => ({ width: 60, height: 40 }),
    closest: (sel) => (sel === '.dk[data-phone-state]' || sel === '.dk' || sel === '[data-fz-owner]' ? dk : null) });
  if (kind) c.getContext(kind);
  return c;
}
function page(canvases) {
  const doc = { hidden: false, querySelectorAll: (sel) => (sel === 'canvas' ? canvases : sel.startsWith('canvas[') ? canvases.filter((c) => c.hasAttribute(SEAT_HOLD)) : []), getAnimations: () => [] };
  const win = { setInterval: () => 1, clearInterval() {}, performance: { now: () => 0 } };
  return { doc, win };
}
const BUDGET = { canvases: 1, anims: 0, videos: 1, seatMs: 1000, turnS: 20 };

test('the rule: which cockpit states keep a frame, and the seat order inside the touch class', () => {
  for (const s of ['prop', 'small', 'open', 'grown', 'big']) assert.equal(holdsFrame(s), true, s);
  for (const s of ['tag', 'home', '']) assert.equal(holdsFrame(s), false, s || 'none');
  assert.deepEqual(['open', 'grown', 'big', 'prop', 'small', 'tag', ''].map(touchRank), [0, 0, 0, 1, 1, 2, 2]);
  const other = { cls: CLASS.touch, rank: 2 }, prop = { cls: CLASS.touch, rank: 1 }, open = { cls: CLASS.touch, rank: 0 };
  const seated = planSeats([other, prop, open], { cap: 2 });
  assert.ok(seated.has(open) && seated.has(prop) && !seated.has(other), 'an opened toy, then a whole prop, before anything else');
  assert.match(LIVE_BUDGET_CSS, /canvas\[data-seat-off\]:not\(\[data-seat-hold\]\) \{ visibility: hidden !important; \}/);
});

test('a frozen 2D context paints nothing and thaws back to the real calls', () => {
  const g = fakeCtx();
  freezeContext(g, true);
  for (const m of FREEZE_CALLS) g[m]();
  g.beginPath();
  assert.equal(g.paints, 0);
  freezeContext(g, false);
  g.drawImage(); g.clearRect();
  assert.equal(g.paints, 2);
  for (const m of FREEZE_CALLS) assert.equal(Object.prototype.hasOwnProperty.call(g, m), false, m);
});

test('without a seat, a whole prop keeps its last frame and stops painting; a tag and the page are hidden as before', () => {
  const seated = canvasIn('open');            // the opened toy takes the one seat first, though it comes last on the page
  const prop = canvasIn('prop');              // the radio's desk in its place
  const tag = canvasIn('tag');                // a toy folded to its tag
  const gl = canvasIn('prop', 'webgl');       // a WebGL canvas in a place: its painter cannot be stopped from here
  const unknown = canvasIn('small', null);    // no context seen yet: never made one by freezing
  const lb = startLiveBudget({ ...page([prop, tag, gl, unknown, seated]), budget: BUDGET });
  assert.equal(seated.hasAttribute(SEAT_OFF), false, 'the opened toy has the seat');
  assert.equal(prop.hasAttribute(SEAT_OFF) && prop.hasAttribute(SEAT_HOLD), true, 'the prop is held, and keeps its frame');
  assert.equal(tag.hasAttribute(SEAT_HOLD), false); assert.equal(tag.hasAttribute(SEAT_OFF), true, 'the tag is hidden');
  assert.equal(gl.hasAttribute(SEAT_HOLD), false, 'WebGL is hidden as before');
  assert.equal(unknown.hasAttribute(SEAT_HOLD), false);
  assert.equal(contextKindOf(unknown), null, 'freezing made no context');
  assert.equal(lb.stats.kept, 1);
  // its painter goes on calling (it never asks seatOff): nothing is drawn
  const g = prop.getContext('2d');
  g.clearRect(); g.drawImage(); g.drawImage();
  assert.equal(g.paints, 0, 'a held frame is not repainted');
  // the seat comes back: it thaws and paints again
  seated.isConnected = false;
  lb.sweep();
  assert.equal(prop.hasAttribute(SEAT_OFF) || prop.hasAttribute(SEAT_HOLD), false);
  g.drawImage();
  assert.equal(g.paints, 1);
  // it folds to its tag without a seat: hidden, and thawed so its painter is its own again
  seated.isConnected = true;
  const fold = canvasIn('prop'); const lb2 = startLiveBudget({ ...page([seated, fold]), budget: BUDGET });
  assert.equal(fold.hasAttribute(SEAT_HOLD), true);
  fold.closest('.dk').dataset.phoneState = 'tag';
  lb2.sweep();
  assert.equal(fold.hasAttribute(SEAT_HOLD), false); assert.equal(fold.hasAttribute(SEAT_OFF), true);
  fold.getContext('2d').fillRect();
  assert.equal(fold.getContext('2d').paints, 1);
  lb2.stop();
});
