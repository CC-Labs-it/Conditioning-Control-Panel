// Pass 21, lane TEACH: the game teaches pass 20 itself. Four prompts at the hand (teach.js): the charge is ready (until
// 3 holds were started), in a hold (the first 3 holds), a Rush's buff (the first 2 times each buff is dealt, about 4 s),
// the ring starts to fill (the first 2 times, about 4 s). One at a time, in the order 2, 1, 3, 4; they rise and fall
// over at least 0.3 s; the counts are kept on the device in one key; teach=off shows nothing, teach=reset forgets.
import test from 'node:test';
import assert from 'node:assert/strict';
import { TEACH, TEACH_LINES, TEACH_WORDS, createTeach, teachKnob, readCounts, teachAllowed, drawTeach, deviceStore } from '../play/teach.js';
import { TOKENS } from '../play/text.js';

function memStore(init = {}) {
  const m = new Map(Object.entries(init));
  return { m, getItem: (k) => (m.has(k) ? m.get(k) : null), setItem: (k, v) => { m.set(k, String(v)); }, removeItem: (k) => { m.delete(k); } };
}
const V = (o = {}) => ({ allowed: true, ready: false, on: false, charge: 0, flat: false, ...o });
function run(t, v, s) { let id = null; for (let i = 0; i < Math.round(s * 60); i++) id = t.step(1 / 60, v); return id; }
// pass 22 (CARDS): prompts 1 and 5 rise TEACH.readyAfterS after the power-up is ready, so a "ready" run lasts R
const R = TEACH.readyAfterS + 0.5;

test('the words are the brief\'s, all lowercase (pass 31: the key names too), and none is an em-dash or an exclamation', () => {
  assert.equal(TEACH_LINES.ready.join(' '), 'squeeze this grip');
  assert.equal(TEACH_LINES.readyFlat.join(' '), 'press the space bar');
  assert.equal(TEACH_LINES.hold.join(' '), 'shoot targets to mark them, the marked targets pop together when time starts again');
  assert.ok(TEACH_LINES.hold.length <= 2, 'the hold prompt breaks into two lines at most');
  assert.equal(TEACH_LINES.chain.join(' '), 'a chain shot jumps to the nearest target');   // pass 27 (CHAIN): the owner's cue for why targets chain
  assert.equal(TEACH_LINES.pierce.join(' '), 'one shot pops every target on its line');
  assert.equal(TEACH_LINES.stream.join(' '), 'hold the trigger to keep shooting on the beat');
  assert.equal(TEACH_LINES.ring.join(' '), 'shots on the beat fill this ring');
  assert.equal(TEACH_LINES.laserReady.join(' '), 'squeeze this grip');
  assert.equal(TEACH_LINES.laserReadyFlat.join(' '), 'press the f key');
  assert.equal(TEACH_LINES.laser.join(' '), 'swing the laser through pictures and bubbles');
  assert.equal(TEACH_LINES.laserRing.join(' '), 'picture cards you shoot fill this ring');
  for (const w of TEACH_WORDS) { assert.ok(!/[–—!]/.test(w), w); assert.ok(w === w.toLowerCase(), w); }
  // pass 32 (lane SHOW): the power-up words are lowercase tokens now, so a prompt's "chain" or "laser" shares the
  // token's cell in the atlas (drawn the same share of its cell, so the same size at the prompt's height); any other
  // word still never clashes
  const SHARED = ['perfect', 'chain', 'pierce', 'stream', 'laser'];
  for (const w of TEACH_WORDS) assert.ok(!TOKENS.includes(w) || SHARED.includes(w), 'no clash with the points tokens: ' + w);
});

test('the knob: off and reset, anything else is on', () => {
  assert.equal(teachKnob(new URLSearchParams('teach=off')), 'off');
  assert.equal(teachKnob(new URLSearchParams('teach=reset')), 'reset');
  assert.equal(teachKnob(new URLSearchParams('teach=x')), 'on');
  assert.equal(teachKnob(new URLSearchParams('')), 'on');
  assert.equal(teachKnob(null), 'on');
});

test('prompt 1 shows while the charge is ready and no hold runs, until 3 holds were started, and the count is kept', () => {
  const st = memStore();
  let t = createTeach({ store: st });
  assert.equal(run(t, V({ ready: true }), R), 'ready');
  assert.ok(t.alpha > 0.99);
  assert.equal(run(t, V({ ready: true, flat: true }), R), 'readyFlat', 'the flat page says Space');
  for (let i = 0; i < 2; i++) { t.onStill({ on: true }); t.onStill({ on: false }); }
  assert.equal(run(t, V({ ready: true }), R), 'ready', 'two holds: still shown');
  t.onStill({ on: true }); t.onStill({ on: false });
  assert.equal(run(t, V({ ready: true }), R), null, 'three holds: never again');
  assert.equal(JSON.parse(st.getItem(TEACH.key)).holds, 3);
  t = createTeach({ store: st });
  assert.equal(run(t, V({ ready: true }), R), null, 'a new page remembers');
});

test('prompt 2 shows in the first 3 holds and leaves when the hold ends; it beats prompt 1', () => {
  const t = createTeach({ store: memStore() });
  run(t, V({ ready: true }), R);
  for (let i = 1; i <= 4; i++) {
    t.onStill({ on: true });
    const id = run(t, V({ on: true }), 1);
    assert.equal(id, i <= 3 ? 'hold' : null, 'hold ' + i);
    t.onStill({ on: false });
    run(t, V(), 1);
    assert.equal(t.shown, null, 'gone after hold ' + i);
  }
});

test('prompt 3: the first 2 times each buff is dealt, about 4 s, each kind its own words', () => {
  const t = createTeach({ store: memStore() });
  for (const kind of ['chain', 'pierce', 'stream', 'chain', 'pierce', 'stream']) {
    t.onBuff({ on: true, kind });
    assert.equal(run(t, V(), 1), kind);
    run(t, V(), 3.2);
    assert.equal(t.shown, null, kind + ' gone after about 4 s');
  }
  t.onBuff({ on: true, kind: 'chain' });
  assert.equal(run(t, V(), 1), null, 'a third chain: nothing');
  t.onBuff({ on: false, kind: 'chain' });
  assert.deepEqual(t.counts.buff, { chain: 2, pierce: 2, stream: 2 });
});

test('prompt 4: the first 2 times the ring starts to fill, about 4 s', () => {
  const t = createTeach({ store: memStore() });
  run(t, V({ charge: 0 }), 0.2);
  assert.equal(run(t, V({ charge: 0.1 }), 1), 'ring');
  run(t, V({ charge: 0.3 }), 3.2);
  assert.equal(t.shown, null, 'gone after about 4 s');
  run(t, V({ ready: true, charge: 1 }), 0.1);
  t.onStill({ on: true }); run(t, V({ on: true }), 0.5); t.onStill({ on: false });
  run(t, V({ charge: 0 }), 1);
  assert.equal(run(t, V({ charge: 0.1 }), 1), 'ring', 'the second fill');
  run(t, V({ charge: 0.2 }), 4);
  run(t, V({ charge: 0 }), 0.2);
  assert.equal(run(t, V({ charge: 0.1 }), 1), null, 'a third fill: nothing');
  assert.equal(t.counts.ring, 2);
});

test('one at a time, 2 over 1 over 3 over 4, and a change waits for the old words to fall', () => {
  const t = createTeach({ store: memStore() });
  t.onBuff({ on: true, kind: 'pierce' });
  run(t, V({ charge: 0 }), 0.05);
  assert.equal(run(t, V({ charge: 0.2 }), 0.6), 'pierce', 'the buff over the ring');
  // the charge gets full: prompt 1 takes over (TEACH.readyAfterS later), but only after the buff's words have fallen
  run(t, V({ ready: true, charge: 1 }), TEACH.readyAfterS - 0.1);
  t.step(1 / 60, V({ ready: true, charge: 1 }));
  assert.equal(t.shown, 'pierce', 'the old words are still falling');
  const a0 = t.alpha;
  run(t, V({ ready: true, charge: 1 }), 0.2);
  assert.ok(t.alpha < a0, 'falling');
  run(t, V({ ready: true, charge: 1 }), 0.3);
  assert.equal(t.shown, 'ready');
  t.onStill({ on: true });
  run(t, V({ on: true }), 0.8);
  assert.equal(t.shown, 'hold', 'the hold over everything');
});

test('a buff prompt kept from showing by prompt 1 goes stale and stays owed; an interrupted ring prompt does not come back late', () => {
  const t = createTeach({ store: memStore() });
  run(t, V({ ready: true, charge: 1 }), R);
  t.onBuff({ on: true, kind: 'chain' });
  run(t, V({ ready: true, charge: 1 }), TEACH.waitS + 1);
  assert.equal(t.shown, 'ready');
  assert.equal(t.counts.buff.chain, 0, 'never seen, so not counted');
  t.onStill({ on: true }); run(t, V({ on: true }), 1); t.onStill({ on: false });
  run(t, V(), 1);
  assert.equal(t.shown, null, 'the stale chain prompt is gone');
  t.onBuff({ on: true, kind: 'chain' });
  assert.equal(run(t, V(), 1), 'chain', 'the next chain teaches it');
  assert.equal(t.counts.buff.chain, 1);
  // the ring prompt starts, prompt 1 takes over for long: when prompt 1 goes the ring words do not return
  const u = createTeach({ store: memStore() });
  run(u, V({ charge: 0 }), 0.1);
  assert.equal(run(u, V({ charge: 0.2 }), 1), 'ring');
  run(u, V({ ready: true, charge: 1 }), TEACH.waitS + 1 + TEACH.readyAfterS);
  u.onStill({ on: true }); run(u, V({ on: true }), 0.5); u.onStill({ on: false });
  assert.equal(run(u, V({ charge: 0 }), 1), null);
  assert.equal(u.counts.ring, 1);
});

test('rise and fall take at least 0.3 s', () => {
  assert.ok(TEACH.inS >= 0.3 && TEACH.outS >= 0.3);
  const t = createTeach({ store: memStore() });
  run(t, V({ ready: true }), TEACH.readyAfterS);
  run(t, V({ ready: true }), 0.25);
  assert.ok(t.alpha < 1 && t.alpha > 0, 'still rising at 0.25 s');
  run(t, V({ ready: true }), 0.2);
  assert.equal(t.alpha, 1);
  run(t, V({ ready: false }), 0.25);
  assert.ok(t.alpha > 0, 'still falling at 0.25 s');
});

test('nothing outside play with the rules on: theater, a take, flow=off and the ghost', () => {
  const base = { flowOn: true, theater: false, recording: false, phase: 'play' };
  assert.equal(teachAllowed(base), true);
  assert.equal(teachAllowed({ ...base, flowOn: false }), false);
  assert.equal(teachAllowed({ ...base, theater: true }), false);
  assert.equal(teachAllowed({ ...base, recording: true }), false);
  assert.equal(teachAllowed({ ...base, phase: 'ready' }), false);
  assert.equal(teachAllowed(base, true), false, 'the ghost');
  const t = createTeach({ store: memStore() });
  assert.equal(run(t, V({ allowed: false, ready: true }), R), null);
});

test('teach=off shows nothing and touches no count; teach=reset forgets the counts at load', () => {
  const st = memStore({ [TEACH.key]: JSON.stringify({ holds: 3, ring: 2, buff: { chain: 2, pierce: 2, stream: 2 } }) });
  const off = createTeach({ mode: 'off', store: st });
  off.onStill({ on: true }); off.onBuff({ on: true, kind: 'chain' });
  assert.equal(run(off, V({ ready: true }), R), null);
  assert.equal(JSON.parse(st.getItem(TEACH.key)).holds, 3, 'untouched');
  const on = createTeach({ store: st });
  assert.equal(run(on, V({ ready: true }), R), null, 'all learnt');
  const reset = createTeach({ mode: 'reset', store: st });
  assert.equal(st.getItem(TEACH.key), null, 'forgotten');
  assert.equal(run(reset, V({ ready: true }), R), 'ready');
});

test('storage that throws or is missing still plays, counting for the page only', () => {
  const bad = { getItem() { throw new Error('denied'); }, setItem() { throw new Error('denied'); }, removeItem() { throw new Error('denied'); } };
  const t = createTeach({ store: bad });
  assert.equal(run(t, V({ ready: true }), R), 'ready');
  t.onStill({ on: true });
  assert.equal(t.counts.holds, 1);
  assert.ok(t.stats().failed >= 2);
  const none = createTeach({ store: null });
  assert.equal(run(none, V({ ready: true }), R), 'ready');
  assert.deepEqual(readCounts('{nonsense'), { holds: 0, ring: 0, buff: { chain: 0, pierce: 0, stream: 0 }, lasers: 0, laserRing: 0, special: { barred: 0, wild: 0 } });
  assert.deepEqual(readCounts(JSON.stringify({ holds: -4, ring: 'x', buff: { chain: 1.7 }, lasers: 2.2 })), { holds: 0, ring: 0, buff: { chain: 1, pierce: 0, stream: 0 }, lasers: 2, laserRing: 0, special: { barred: 0, wild: 0 } });
  // a getter that throws on reaching localStorage itself
  const had = Object.getOwnPropertyDescriptor(globalThis, 'localStorage');
  Object.defineProperty(globalThis, 'localStorage', { configurable: true, get() { throw new Error('SecurityError'); } });
  try { assert.equal(deviceStore(), null); } finally { if (had) Object.defineProperty(globalThis, 'localStorage', had); else delete globalThis.localStorage; }
});

test('drawTeach lays each line centred, word by word, on the text layer, and draws nothing at no strength', () => {
  const glyphs = [];
  const text = { widthOf: (toks, n, h) => toks[0].length * 0.4 * h, glyph: (t, x, y, z, h, r, g, b, a) => glyphs.push({ t, x, y, z, h, a }) };
  const n = drawTeach(text, 'hold', 1, { x: 0, y: 1, z: -0.5 }, { x: 0, y: 1.2, z: 0 }, [255, 255, 255], 0.013);
  assert.equal(n, 2);
  assert.equal(glyphs.length, TEACH_LINES.hold.join(' ').split(' ').length);
  const ys = [...new Set(glyphs.map((g) => g.y.toFixed(5)))];
  assert.equal(ys.length, 2, 'two lines');
  const first = glyphs.filter((g) => g.y.toFixed(5) === ys[0]);
  const xs = first.map((g) => g.x);
  assert.ok(xs.every((x, i) => i === 0 || x > xs[i - 1]), 'left to right');
  assert.ok(Math.abs(xs[0] + xs[xs.length - 1]) < 0.06, 'about centred');
  glyphs.length = 0;
  assert.equal(drawTeach(text, 'ready', 0, { x: 0, y: 1, z: -0.5 }, { x: 0, y: 1.2, z: 0 }, [255, 255, 255]), 0);
  assert.equal(glyphs.length, 0);
});

// ---- the play lane mounted in node: the prompt reaches the text layer, and teach=off adds nothing
import { stage, mountIt, frames } from './stage-harness.mjs';

test('mounted: with the charge ready the flat page shows prompt 1 on the text layer; teach=off shows none', async () => {
  for (const q of ['teach=reset', 'teach=off']) {
    const s = stage(q);
    s.cut.flowDev({ charge: true });
    const h = await mountIt(s);
    await frames(s, h, R);
    const st = h.api.stats();
    if (q === 'teach=off') { assert.equal(st.teach.shown, null); assert.equal(st.glyphs, 0, 'no glyph at rest'); }
    else { assert.equal(st.teach.shown, 'readyFlat'); assert.equal(st.glyphs, 'press the space bar'.split(' ').length); }
    assert.ok(h.api.squeeze('right'));
    await frames(s, h, 0.8);
    const s2 = h.api.stats();
    assert.equal(s2.teach.shown, q === 'teach=off' ? null : 'hold');
    if (q !== 'teach=off') assert.equal(s2.teach.counts.holds, 1);
    h.dispose();
  }
});
