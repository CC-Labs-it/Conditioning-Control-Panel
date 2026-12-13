// node --test dome/cut/tests/play-smoke.test.mjs   the PLAY lane (round 4, lane SHOOT: the shooter) mounted in node with
// three.js and small stand-ins for the canvas, the network and the session. A trigger press (a click on the flat page)
// fires one shot; the nearest target on a generous aim is hit; THE RULE ABOVE ALL RULES: anything in the air is hit in
// the frame it appears, far away, travelling, and in the frame before it is gone; a hit on the beat is PERFECT; a
// missed shot costs nothing; what nobody shoots just leaves. No browser.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';
import { createCut, PLAY } from '../core/contract.js';
import { KINDS } from '../play/payload.js';
import { createAudio } from '../core/audio.js';
import { pointAt, SCORE } from '../play/rules.js';
import { FEEL } from '../play/shotFx.js';
// pass 16 (SHOT2): a hit decided at the press plays when its shot lands, at most FEEL.headMaxS later
const LAND = FEEL.headMaxS + 2 / 60;

// ---- stand-ins: a 2D canvas that draws nothing, a fetch and an image decoder that hand back a picture -------------
class Ctx2D {
  constructor(c) { this.canvas = c; this.font = ''; }
  measureText(s) { return { width: String(s).length * 40 }; }
  getImageData(x, y, w, h) { return { data: new Uint8ClampedArray(w * h * 4).fill(128) }; }
}
for (const m of ['clearRect', 'fillRect', 'fillText', 'strokeText', 'drawImage', 'save', 'restore', 'beginPath', 'closePath', 'moveTo', 'lineTo', 'arc', 'arcTo', 'quadraticCurveTo', 'fill', 'stroke', 'scale', 'translate', 'rotate', 'setTransform', 'putImageData', 'rect', 'clip']) Ctx2D.prototype[m] = function () {};
Ctx2D.prototype.createLinearGradient = () => ({ addColorStop() {} });
Ctx2D.prototype.createRadialGradient = () => ({ addColorStop() {} });
globalThis.OffscreenCanvas = class { constructor(w, h) { this.width = w; this.height = h; } getContext() { return new Ctx2D(this); } };
globalThis.fetch = async () => ({ ok: true, status: 200, blob: async () => ({}), arrayBuffer: async () => new ArrayBuffer(8), headers: { get: () => 'image/jpeg' } });
globalThis.createImageBitmap = async () => ({ width: 800, height: 1000, close() {} });

// the DtRH settings module imports from the web root ('/dtrh/...'), as the page serves it
const webRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..', '..', '..');
registerHooks({ resolve(spec, ctx, next) { return spec.startsWith('/dtrh/') ? { url: pathToFileURL(path.join(webRoot, spec)).href, shortCircuit: true } : next(spec, ctx); } });
const THREE = await import('../../../dtrh/vendor/three/three.module.min.js');
const { mount } = await import('../play/index.js');

/** A canvas that only keeps its listeners, 1280 by 720 CSS pixels. */
function fakeCanvas() {
  const on = {};
  return {
    addEventListener(n, f) { (on[n] || (on[n] = [])).push(f); },
    removeEventListener(n, f) { if (on[n]) on[n] = on[n].filter((g) => g !== f); },
    getBoundingClientRect() { return { left: 0, top: 0, width: 1280, height: 720 }; },
    fire(n, e) { for (const f of on[n] || []) f(e); },
  };
}

function stage(query = '', { canvas = null, presenting = false, controllers = null } = {}) {
  const cut = createCut();
  cut.audio = createAudio({ AudioContextCtor: null });
  const scene = new THREE.Scene();
  const head = new THREE.PerspectiveCamera();
  const xr = { presenting, on: () => () => {}, addRayTarget: () => () => {}, haptics: [], head, rig: new THREE.Group(), hands: {} };
  xr.haptic = (hand) => { xr.haptics.push(hand); return 1; };
  const renderer = { xr: { getController: (i) => (controllers ? controllers[i] : null) }, domElement: canvas, info: { render: { calls: 0 } }, initTexture() {} };
  const field = new THREE.Group();
  scene.add(field);
  const camera = new THREE.PerspectiveCamera(75, 16 / 9, 0.05, 60);
  scene.add(camera);
  let picked = 0, released = 0;
  const media = { items: [{ id: 'x' }], pick: async () => [{ id: 'p' + (++picked), url: '/still', remote: true }], release: () => { released++; } };
  const dome = { preset: null, on: () => () => {} };
  const events = { spawn: [], shot: [], pop: [], cut: [], wordcut: [], miss: [], payload: [], score: 0 };
  for (const k of ['spawn', 'shot', 'pop', 'cut', 'wordcut', 'miss', 'payload']) cut.on(k, (e) => events[k].push({ ...e, now: cut.time() }));
  cut.on('score', () => { events.score++; });
  return { cut, xr, renderer, field, scene, camera, media, dome, events, canvas, counts: () => ({ picked, released }),
    params: new URLSearchParams(query), boot: { camera, motion: { level: 'full' } } };
}
async function mountIt(s) {
  const h = await mount({ THREE, renderer: s.renderer, scene: s.scene, world: new THREE.Group(), field: s.field, xr: s.xr, dome: s.dome, media: s.media, cut: s.cut, boot: s.boot, params: s.params });
  s.cut.setPhase('play');
  return h;
}
/** Steps the clock and the lane; before(t) runs after the clock moved and before the lane's frame. */
async function frames(s, h, seconds, before = null, dt = 1 / 60) {
  const steps = Math.round(seconds / dt);
  for (let i = 0; i < steps; i++) {
    s.cut.tick(dt);
    if (before) before(s.cut.time(), dt);
    h.frame(dt);
    if (i % 30 === 0) await new Promise((r) => setImmediate(r));   // the picture loads resolve between frames
  }
}
const far = (p) => Math.hypot(p.x, p.y, p.z);
const HAND = { x: 0.17, y: -0.3, z: -0.28 };

test('the ghost shoots: bubbles and cards hit at any moment, mostly on the beat, one in five left, every kind comes round', async () => {
  const s = stage('auto=1');
  const h = await mountIt(s);
  await frames(s, h, 60);
  const st = h.api.stats(), ev = s.events;
  assert.ok(st.bubbles >= 5 && st.cards >= 5, 'both kinds of target appeared: ' + st.bubbles + ' bubbles, ' + st.cards + ' cards');
  for (const k of ['subliminal', 'spiral', 'glitch', 'flash']) assert.ok(st.kinds[k] >= 1, 'the ' + k + ' bubble came round');
  assert.equal(ev.shot.length, st.shots, "'shot' for every press");
  assert.ok(st.hits.bubble >= 4 && st.hits.card >= 4, 'hits: ' + JSON.stringify(st.hits));
  const shotPops = ev.pop.filter((p) => p.by === 'shot'), edgePops = ev.pop.filter((p) => p.by === 'edge');
  assert.equal(shotPops.length + edgePops.length, ev.pop.length, "every 'pop' is by a shot or by the edge");
  assert.equal(shotPops.length, st.hits.bubble);
  assert.equal(edgePops.length, st.edgePops);
  assert.equal(ev.cut.length, st.hits.card);
  for (const p of shotPops) {
    assert.ok(p.hand === 'left' || p.hand === 'right'); assert.ok(p.point && typeof p.onBeat === 'boolean');
    assert.ok(p.power >= 0 && p.power <= 1, 'a shot pop carries its power: ' + p.power);
  }
  for (const p of edgePops) { assert.equal(p.power, 1); assert.equal(p.onBeat, false); assert.equal(p.hand, null); }
  const hits = shotPops.length + ev.cut.length;
  const perfect = shotPops.concat(ev.cut).filter((e) => e.onBeat).length;
  assert.ok(perfect >= hits * 0.55 && perfect < hits, 'most on the beat, some off it: ' + perfect + ' of ' + hits);
  assert.ok(st.ghost.first >= 1 && st.firstFrame >= 1, 'a target shot in its first frame: ' + JSON.stringify(st.ghost));
  assert.ok(st.ghost.later >= 1 && st.ghost.late >= 1 && st.ghost.off >= 1, 'shots on a later beat, late, and off the beat');
  assert.ok(st.ghost.unshot >= 2, 'about one in five left unshot');
  // round 5: a probe sees all three: bubbles shot early, shot late, and left to pop themselves at the edge
  assert.ok(st.power.early >= 1 && st.power.late >= 1 && st.power.edge >= 1, 'early, late and at the edge: ' + JSON.stringify(st.power));
  assert.equal(st.left.bubble, 0, 'a bubble never just leaves now');
  const left = st.left.card + st.edgePops;
  assert.ok(left >= 2 && left <= Math.ceil((st.bubbles + st.cards + st.flashCards) / 3), 'left: ' + left);
  assert.equal(ev.miss.length, st.left.card, "'miss' only for a card that passed");
  assert.equal(s.cut.score.misses, 0, 'leaving is no penalty');
  assert.ok(st.flashCards >= 3, 'a flash bubble threw its cards: ' + st.flashCards);
  for (const p of ev.payload) { assert.ok(KINDS.includes(p.kind)); assert.ok(p.power >= 0 && p.power <= 1); }
  assert.ok(ev.payload.length >= 2, 'the shot bubbles played their effects: ' + ev.payload.length);
  assert.ok(st.hitDist.far >= 2 && st.hitDist.near + st.hitDist.mid >= 1, 'hit far out and nearer: ' + JSON.stringify(st.hitDist));
  assert.equal(s.cut.score.pops + s.cut.score.cuts, hits);
  assert.ok(s.cut.score.score > 0 && s.cut.score.best >= 3);
  assert.equal(st.noPicture, 0);
  const names = s.field.children.map((c) => c.name);
  for (const n of ['cut-bubbles', 'cut-cards', 'cut-sparks', 'cut-text', 'cut-aims']) assert.ok(names.includes(n), n);
  assert.ok(!names.includes('cut-beams'), 'the beam is gone');
  h.dispose();
  const c = s.counts();
  assert.ok(c.released >= c.picked - 1, 'every picture lent is given back');
});

test('zen: with nobody shooting the cards leave and the bubbles pop themselves at the edge, scoring nothing', async () => {
  const s = stage('');
  const h = await mountIt(s);
  await frames(s, h, 24);
  const st = h.api.stats();
  assert.ok(st.spawned >= 5);
  assert.equal(s.events.shot.length, 0);
  assert.equal(s.events.cut.length, 0);
  assert.ok(s.events.pop.length >= 2 && s.events.pop.every((p) => p.by === 'edge' && p.power === 1), 'the bubbles popped at the edge');
  assert.ok(st.left.card >= 2, 'the cards left: ' + JSON.stringify(st.left));
  assert.equal(st.left.bubble, 0);
  assert.ok(s.events.miss.every((m) => m.kind === 'card'), "no bubble 'miss'");
  assert.deepEqual([s.cut.score.score, s.cut.score.combo, s.cut.score.misses, s.cut.score.pops], [0, 0, 0, 0]);
  assert.ok(s.events.payload.length >= 1 && s.events.payload.every((p) => p.power === 1), 'an edge pop plays its effect in full');
  h.dispose();
});

test('THE RULE: a bubble and a card are each hit in the very frame they appear', async () => {
  const s = stage('');
  s.cut.setPlan([
    { type: 'bubble', kind: 'subliminal', at: 1.0, popAt: 1.42, az: -12, el: 10 },
    { type: 'card', at: 2.0, popAt: 2.42, az: 14, el: 8 },
  ]);
  const h = await mountIt(s);
  // the moment a target is dealt (its 'spawn', inside the lane's frame) a shot is pressed straight at it
  s.cut.on('spawn', (e) => h.api.fireAt(e.point, 'right', HAND));
  await frames(s, h, 3);
  const [b, c] = s.events.spawn;
  const pop = s.events.pop.find((e) => e.id === b.id), hit = s.events.cut.find((e) => e.id === c.id);
  assert.ok(pop, 'the bubble was hit');
  assert.ok(hit, 'the card was hit');
  assert.equal(pop.t, b.now, 'in the frame it appeared');
  assert.equal(hit.t, c.now, 'in the frame it appeared');
  assert.ok(pop.t - 1.0 < 1 / 60 + 1e-9 && hit.t - 2.0 < 1 / 60 + 1e-9, 'its first frame: ' + pop.t + ', ' + hit.t);
  assert.ok(far(pop.point) > 3.5 && far(hit.point) > 3.5, 'far out');
  assert.equal(h.api.stats().firstFrame, 2);
  assert.equal(pop.onBeat, false, 'a lead before its kick is off the beat (its kick is 0.42 s on): it still scores');
  assert.ok(s.cut.score.score >= SCORE.bubble + SCORE.card);
  h.dispose();
});

test('THE RULE: a card is hit far away on its kick, travelling, and close at the edge', async () => {
  const s = stage('');
  s.cut.setPlan([
    { type: 'card', at: 2.58, popAt: 3.0, az: -10, el: 8 },
    { type: 'card', at: 5.58, popAt: 6.0, az: 12, el: 10 },
    { type: 'card', at: 9.18, popAt: 9.6, az: 0, el: 6 },
  ]);
  const h = await mountIt(s);
  const want = [{ id: null }, { id: null }, { id: null }];
  await frames(s, h, 17, (t) => {
    for (const c of h.api.targets().cards) {
      if (Math.abs(c.popAt - 3.0) < 1e-6 && t >= 3.0 && !want[0].id) { want[0].id = c.id; h.api.fireAt(c, 'left', HAND); }
      if (Math.abs(c.popAt - 6.0) < 1e-6 && t >= 7.2 && !want[1].id) { want[1].id = c.id; h.api.fireAt(c, 'right', HAND); }
      if (Math.abs(c.popAt - 9.6) < 1e-6 && t >= c.edgeAt + 0.1 && !want[2].id) { want[2].id = c.id; h.api.fireAt(c, 'right', HAND); }
    }
  });
  const hits = want.map((w) => s.events.cut.find((e) => e.id === w.id));
  assert.ok(hits.every(Boolean), 'all three were hit');
  assert.ok(far(hits[0].point) > 3.5, 'far: ' + far(hits[0].point).toFixed(2));
  assert.equal(hits[0].onBeat, true, 'on its kick: PERFECT');
  assert.ok(far(hits[1].point) > 1.2 && far(hits[1].point) < 3.5, 'travelling: ' + far(hits[1].point).toFixed(2));
  assert.ok(far(hits[2].point) < 1, 'close, at the edge: ' + far(hits[2].point).toFixed(2));
  h.dispose();
});

test('THE RULE: a bubble and a card are each hit in the last frame before they are gone', async () => {
  const s = stage('');
  s.cut.setPlan([
    { type: 'bubble', kind: 'spiral', at: 1.38, popAt: 1.8, az: -12, el: 10 },
    { type: 'card', at: 4.58, popAt: 5.0, az: 14, el: 8 },   // pass 27: later, so the two never reach the edge together (the longer flights)
  ]);
  const h = await mountIt(s);
  const ends = new Map(), fired = new Set();
  await frames(s, h, 16, (t, dt) => {   // pass 27: the flights are about 40 % longer
    const T = h.api.targets();
    for (const x of T.bubbles.concat(T.cards)) {
      ends.set(x.id, x.endAt);
      // the frame about to be drawn is its last: the next one would be at or past its end
      if (!fired.has(x.id) && t < x.endAt && t + dt >= x.endAt - 1e-9) { fired.add(x.id); h.api.fireAt(x, 'right', { x: 0, y: 0, z: 0 }); }
    }
  });
  assert.equal(fired.size, 2, 'both reached their last frame');
  const [b, c] = s.events.spawn;
  const pop = s.events.pop.find((e) => e.id === b.id), hit = s.events.cut.find((e) => e.id === c.id);
  assert.ok(pop && hit, 'both were hit in their last frame');
  assert.ok(ends.get(b.id) - pop.t <= 1 / 60 + 1e-9 && ends.get(c.id) - hit.t <= 1 / 60 + 1e-9, 'within a frame of its end');
  assert.ok(pop.t < ends.get(b.id) && hit.t < ends.get(c.id), 'and before it');
  assert.equal(h.api.stats().lastFrame, 2);
  assert.equal(s.events.miss.length, 0, 'neither left unshot');
  h.dispose();
});

test('perfect: a hit on the beat pays double, an off-beat hit still scores, a shot into the room costs nothing', async () => {
  const s = stage('');
  s.cut.setPlan([
    { type: 'bubble', kind: 'subliminal', at: 1.38, popAt: 1.8, az: -12, el: 10 },
    { type: 'bubble', kind: 'subliminal', at: 4.38, popAt: 4.8, az: 12, el: 10 },
  ]);
  const h = await mountIt(s);
  const beat = 60 / s.cut.grid.bpm;
  let a = null, b = null, miss = false;
  await frames(s, h, 6, (t) => {
    const T = h.api.targets().bubbles;
    const one = T.find((x) => Math.abs(x.popAt - 1.8) < 1e-6), two = T.find((x) => Math.abs(x.popAt - 4.8) < 1e-6);
    if (!miss && t >= 0.5) { miss = true; h.api.fire('left', HAND, { x: 0, y: -1, z: 0.2 }); }
    if (one && !a && t >= 1.8) { a = one.id; h.api.fireAt(one, 'right', HAND); }
    if (two && !b && t >= 4.8 + beat * 0.5) { b = two.id; h.api.fireAt(two, 'right', HAND); }
  });
  const shot0 = s.events.shot[0];
  assert.equal(shot0.hit, null, 'the first shot met nothing');
  const p1 = s.events.pop.find((e) => e.id === a), p2 = s.events.pop.find((e) => e.id === b);
  assert.equal(p1.onBeat, true);
  assert.equal(p2.onBeat, false);
  assert.equal(s.events.shot.length, 3);
  assert.deepEqual(s.events.shot.slice(1).map((e) => e.hit && e.hit.type), ['bubble', 'bubble']);
  // the first hit: base x2 and one streak step; the second: base and two
  assert.equal(s.cut.score.score, SCORE.bubble * 2 + SCORE.comboStep + SCORE.bubble + SCORE.comboStep * 2);
  assert.equal(s.cut.score.combo, 2, 'the missed shot broke nothing');
  h.dispose();
});

test('the nearest target on the aim wins, the cone is generous far out, and a flash bubble throws three cards to shoot', async () => {
  const s = stage('');
  s.cut.setPlan([
    { type: 'bubble', kind: 'flash', at: 1.0, popAt: 1.42, az: 0, el: 8, cards: [{ cutAt: 3.4, az: -15, el: -2 }, { cutAt: 3.6, az: 0, el: 1 }, { cutAt: 3.8, az: 15, el: -2 }] },
  ]);
  const h = await mountIt(s);
  await frames(s, h, 1.5);
  const B = h.api.targets().bubbles[0];
  // a shot 2 degrees off the far bubble's edge still takes it (the far cone is wider than PLAY.aimConeDeg)
  const o = { x: 0, y: 0, z: 0 };
  const d = Math.hypot(B.x, B.y, B.z);
  const edgeDeg = Math.asin(B.r / d) * 180 / Math.PI;
  const off = (edgeDeg + 6) * Math.PI / 180;
  const dir = (a) => { const az = Math.atan2(B.x, -B.z) + a; const el = Math.asin(B.y / d); return { x: Math.cos(el) * Math.sin(az), y: Math.sin(el), z: -Math.cos(el) * Math.cos(az) }; };
  h.api.fire('right', o, dir(off));
  await frames(s, h, 1 / 60);
  assert.equal(s.events.shot[0].hit, null, 'six degrees off misses');
  h.api.fire('right', o, dir((edgeDeg + 2) * Math.PI / 180));
  await frames(s, h, LAND);
  const pop = s.events.pop[0];
  assert.ok(pop && pop.id === B.id && pop.kind === 'flash', 'two degrees off the edge hits');
  await frames(s, h, 0.3);
  const thrown = h.api.targets().cards.filter((c) => c.src === 'flash');
  assert.equal(thrown.length, PLAY.flashCards, 'three cards in the air');
  assert.equal(s.events.payload.length, 0, 'a flash plays no dome effect: its cards are its effect');
  // the middle card in front of a far one: a shot through both takes the nearer
  const mid = thrown.sort((a, b) => Math.abs(a.x) - Math.abs(b.x))[0];
  h.api.fireAt(mid, 'right', { x: 0, y: 0, z: 0 });
  await frames(s, h, LAND);
  assert.equal(s.events.cut[0].id, mid.id);
  assert.ok(s.events.cut[0].bubble === B.id);
  h.dispose();
});

test('a shot bubble plays its own effect: subliminal, spiral and glitch each emit their payload', async () => {
  const s = stage('');
  s.cut.setPlan([
    { type: 'bubble', kind: 'subliminal', at: 1.0, popAt: 1.42, az: -14, el: 10 },
    { type: 'bubble', kind: 'spiral', at: 4.0, popAt: 4.42, az: 0, el: 10 },
    { type: 'bubble', kind: 'glitch', at: 7.0, popAt: 7.42, az: 14, el: 10 },
  ]);
  const h = await mountIt(s);
  const done = new Set();
  await frames(s, h, 9, (t) => { for (const b of h.api.targets().bubbles) if (t >= b.popAt && !done.has(b.id)) { done.add(b.id); h.api.fireAt(b); } });
  assert.deepEqual(s.events.payload.map((p) => p.kind), ['subliminal', 'spiral', 'glitch']);
  for (const p of s.events.payload) assert.ok(s.events.pop.some((e) => e.id === p.id && e.kind === p.kind));
  h.dispose();
});

test('words: a word in cut.live.words is hit, wordcut is emitted with its text and booked once', async () => {
  const s = stage('');
  s.cut.setPlan([]);
  s.cut.setWords([{ id: 'w1', text: 'deeper', showAt: 0.5, flyAt: 1.0, cutAt: 3, az: 8, el: 6, strong: true, src: 'placed', card: null }]);
  const h = await mountIt(s);
  const W = s.cut.live.words;
  const pos = pointAt(8, 6, 2.6);
  let shot = false;
  await frames(s, h, 2, (t) => {
    // a stand-in for the words lane: the word in the air from 1.0 s, flat to the eye
    if (t >= 1.0) {
      W.n = 1;
      const e = W.list[0];
      e.id = 'w1'; e.pos.x = pos.x; e.pos.y = pos.y; e.pos.z = pos.z;
      const L = far(pos); const f = { x: -pos.x / L, z: -pos.z / L };
      e.right.x = f.z; e.right.y = 0; e.right.z = -f.x; e.up.x = 0; e.up.y = 1; e.up.z = 0; e.hw = 0.3; e.hh = 0.08;
      if (!shot && t >= 1.4) { shot = true; h.api.fireAt(pos, 'left', { x: -0.17, y: -0.3, z: -0.28 }); }
    }
  });
  const wc = s.events.wordcut[0];
  assert.ok(wc, 'wordcut was emitted');
  assert.deepEqual([wc.id, wc.text, wc.strong, wc.hand], ['w1', 'deeper', true, 'left']);
  assert.equal(s.events.shot[0].hit.type, 'word');
  assert.equal(s.cut.score.words, 1);
  const score = s.cut.score.score;
  s.cut.emit('wordcut', { id: 'w1', text: 'deeper', t: 2, onBeat: true });
  assert.equal(s.cut.score.score, score, 'booked once');
  h.dispose();
});

test('the headset: a trigger press fires one shot along that hand, holding fires nothing more, the white laser is set aside while playing', async () => {
  const ctl = [new THREE.Group(), new THREE.Group()];
  const s = stage('', { presenting: true, controllers: ctl });
  for (const c of ctl) s.scene.add(c);
  const laser = new THREE.Line(new THREE.BufferGeometry(), new THREE.LineBasicMaterial());
  ctl[1].add(laser);
  s.cut.setPlan([{ type: 'card', at: 1.0, popAt: 1.42, az: 6, el: 8 }]);
  const h = await mountIt(s);
  ctl[1].dispatchEvent({ type: 'connected', data: { handedness: 'right' } });
  await frames(s, h, 1.42);
  assert.equal(laser.visible, false, 'the session laser is set aside while the level plays');
  const c = h.api.targets().cards[0];
  // the right hand aims at the card (three's lookAt turns +Z toward the point, so turn round)
  ctl[1].position.set(HAND.x, HAND.y, HAND.z); ctl[1].lookAt(c.x, c.y, c.z); ctl[1].rotateY(Math.PI); ctl[1].updateMatrixWorld(true);
  await frames(s, h, 2 / 60);
  assert.ok(s.cut.live.aim[1].on && s.cut.live.aim[1].hand === 'right', 'the right aim is live');
  assert.equal(s.events.shot.length, 0, 'no press, no shot');
  ctl[1].dispatchEvent({ type: 'selectstart' });
  await frames(s, h, 0.5);   // held: nothing more
  assert.equal(s.events.shot.length, 1);
  assert.equal(s.events.cut[0].id, c.id);
  assert.equal(s.events.cut[0].hand, 'right');
  assert.ok(s.xr.haptics.includes('right'), 'the hand felt it');
  s.cut.setPhase('done');
  await frames(s, h, 1 / 60);
  assert.equal(laser.visible, true, 'and shown again for the panels');
  h.dispose();
});

test('the flat page: a click fires at the pointer and hits what is under it; the aim follows the pointer', async () => {
  const canvas = fakeCanvas();
  const s = stage('', { canvas });
  s.cut.setPlan([{ type: 'bubble', kind: 'subliminal', at: 1.0, popAt: 1.42, az: -6, el: 6 }]);
  const h = await mountIt(s);
  await frames(s, h, 1.5);
  const b = h.api.targets().bubbles[0];
  assert.ok(Number.isFinite(b.sx), 'the bubble is on the canvas');
  canvas.fire('pointermove', { clientX: b.sx, clientY: b.sy });
  await frames(s, h, 1 / 60);
  assert.equal(s.cut.live.aim[2].on, true);
  assert.equal(s.events.shot.length, 0, 'moving fires nothing');
  canvas.fire('pointerdown', { clientX: b.sx, clientY: b.sy, button: 0 });
  await frames(s, h, LAND);
  assert.equal(s.events.pop[0].id, b.id);
  assert.equal(s.events.pop[0].hand, 'mouse');
  canvas.fire('pointerdown', { clientX: 5, clientY: 5, button: 2 });
  await frames(s, h, 1 / 60);
  assert.equal(s.events.shot.length, 1, 'only the main button fires');
  h.dispose();
});

test('cut.live is written every frame: the bubbles with their kinds, the cards with their frames, the aims', async () => {
  const s = stage('auto=1');
  const h = await mountIt(s);
  let checked = 0, mostB = 0, mostC = 0;
  await frames(s, h, 12, () => {
    if (checked++ === 0) return;
    const L = s.cut.live, T = h.api.targets();
    assert.equal(L.bubbles.n, T.bubbles.length);
    assert.equal(L.cards.n, T.cards.length);
    for (let i = 0; i < L.bubbles.n; i++) { const e = L.bubbles.list[i]; assert.ok(T.bubbles.find((b) => b.id === e.id && b.kind === e.kind)); assert.ok(e.r > 0); }
    for (let i = 0; i < L.cards.n; i++) { const e = L.cards.list[i]; assert.ok(e.hw > 0 && e.hh > e.hw * 0.5); assert.ok(Math.abs(Math.hypot(e.up.x, e.up.y, e.up.z) - 1) < 1e-6); }
    assert.deepEqual(L.aim.map((a) => a.hand), ['left', 'right', 'mouse']);
    assert.ok(L.blades.every((b) => !b.on), 'no blades');
    mostB = Math.max(mostB, L.bubbles.n); mostC = Math.max(mostC, L.cards.n);
  });
  assert.ok(mostB >= 1 && mostC >= 1, mostB + ' bubbles, ' + mostC + ' cards at most');
  h.dispose();
});

test('the streak eases down slowly while targets are in the air, never to zero at once', async () => {
  const s = stage('');
  const h = await mountIt(s);
  s.cut.score.combo = 9; s.cut.score.best = 9;
  const seen = [];
  await frames(s, h, 16, () => seen.push(s.cut.score.combo));
  for (let i = 1; i < seen.length; i++) assert.ok(seen[i - 1] - seen[i] <= 1, 'one step at a time');
  assert.ok(seen[seen.length - 1] < 9, 'it eased down: ' + seen[seen.length - 1]);
  assert.ok(seen[seen.length - 1] >= 1, 'not to zero in one stretch');
  assert.equal(s.cut.score.best, 9);
  h.dispose();
});

test('a seek back clears what was alive with no misses', async () => {
  const s = stage('');
  const h = await mountIt(s);
  await frames(s, h, 2.6);
  const before = h.api.stats();
  assert.ok(before.liveBubbles + before.liveCards >= 1);
  s.cut.setClock(() => 0);
  h.frame(1 / 60);
  const after = h.api.stats();
  assert.equal(after.liveBubbles + after.liveCards, 0);
  assert.equal(s.events.miss.length, 0);
  assert.equal(s.cut.live.cards.n + s.cut.live.bubbles.n, 0);
  assert.ok(after.seeks >= 1);
  h.dispose();
});

// ---------------------------------------------------------------- round 5: bubbles come at the player, and power
const angOf = (p) => { const d = far(p); return { az: Math.atan2(p.x, -p.z) * 180 / Math.PI, el: Math.asin(p.y / d) * 180 / Math.PI }; };

test('round 5: a bubble comes at the player from its first frame to its last, shot in both, power near 0 then near 1', async () => {
  const s = stage('');
  s.cut.setPlan([
    { type: 'bubble', kind: 'subliminal', at: 1.0, popAt: 1.42, az: -12, el: 10 },
    { type: 'bubble', kind: 'spiral', at: 1.38, popAt: 1.8, az: 14, el: 12 },
  ]);
  const h = await mountIt(s);
  s.cut.on('spawn', (e) => { if (e.popAt < 1.5) h.api.fireAt(e.point, 'right', HAND); });
  const seen = [];
  let fired = false, edgeAt = 0;
  await frames(s, h, 13, (t, dt) => {   // pass 27: the flights are about 40 % longer
    const b = h.api.targets().bubbles.find((x) => Math.abs(x.popAt - 1.8) < 1e-6);
    if (!b || fired) return;
    edgeAt = b.edgeAt;
    seen.push({ d: b.dist, ang: Math.asin(Math.min(1, b.r / b.dist)), power: b.power });
    if (t < b.endAt && t + dt >= b.endAt - 1e-9) { fired = true; h.api.fireAt(b, 'right', { x: 0, y: 0, z: 0 }); }
  });
  const beat = 60 / s.cut.grid.bpm;
  assert.ok(Math.abs(edgeAt - (1.8 + PLAY.approachBeats * beat)) < 1e-6, 'it reaches the edge PLAY.approachBeats beats after its kick');
  assert.ok(seen.length > 100, 'followed it all the way: ' + seen.length + ' frames');
  for (let i = 1; i < seen.length; i++) {
    assert.ok(seen[i].d < seen[i - 1].d + 1e-9, 'it comes nearer every frame');
    assert.ok(seen[i].power >= seen[i - 1].power, 'its power only rises');
  }
  assert.ok(seen[0].d > 3.5 && seen[seen.length - 1].d < 1, 'far out to the edge: ' + seen[0].d + ' to ' + seen[seen.length - 1].d);
  assert.ok(seen[seen.length - 1].ang > 2 * seen[Math.floor(seen.length / 4)].ang, 'bigger to the eye as it comes');
  const [first, last] = [s.events.pop.find((p) => p.kind === 'subliminal'), s.events.pop.find((p) => p.kind === 'spiral')];
  assert.ok(first && last, 'both shot');
  assert.equal(first.by, 'shot'); assert.equal(last.by, 'shot');
  assert.ok(first.power < 0.02, 'shot in its first frame: power ' + first.power);
  assert.ok(last.power > 0.98, 'shot in its last frame: power ' + last.power);
  assert.ok(far(last.point) < 1, 'close, at the edge');
  assert.equal(h.api.stats().edgePops, 0, 'neither reached the edge unshot');
  assert.deepEqual(s.events.payload.map((p) => p.power), [first.power, last.power], "'payload' carries the power");
  h.dispose();
});

test('round 5: the later a bubble is shot the more power it carries, on its pop and on its effect', async () => {
  const s = stage('');
  s.cut.setPlan([
    { type: 'bubble', kind: 'spiral', at: 1.38, popAt: 1.8, az: -10, el: 10 },
    { type: 'bubble', kind: 'glitch', at: 8.58, popAt: 9.0, az: 0, el: 12 },
    { type: 'bubble', kind: 'subliminal', at: 15.78, popAt: 16.2, az: 10, el: 10 },
  ]);
  const h = await mountIt(s);
  const when = { 1.8: (b) => b.popAt, 9.0: (b) => b.popAt + 4.5, 16.2: (b) => b.edgeAt - 0.1 };
  const done = new Set();
  await frames(s, h, 28, (t) => {   // pass 27: the flights are about 40 % longer (and the mid shot a little later)
    for (const b of h.api.targets().bubbles) {
      const key = Object.keys(when).find((k) => Math.abs(b.popAt - Number(k)) < 1e-6);
      if (key && !done.has(key) && t >= when[key](b)) { done.add(key); h.api.fireAt(b, 'left', { x: 0, y: 0, z: 0 }); }
    }
  });
  const pops = s.events.pop;
  assert.deepEqual(pops.map((p) => p.by), ['shot', 'shot', 'shot']);
  const pw = pops.map((p) => p.power);
  assert.ok(pw[0] < 0.2 && pw[1] > 0.4 && pw[1] < 0.75 && pw[2] > 0.95, 'early, mid way, late: ' + pw.join(', '));
  assert.deepEqual(s.events.payload.map((p) => p.power), pw, 'each effect plays at its bubble\'s power');
  const st = h.api.stats();
  assert.deepEqual([st.power.early, st.power.mid, st.power.late, st.power.edge], [1, 1, 1, 0]);
  assert.equal(st.payload.last.kind, 'subliminal');
  assert.ok(st.payload.last.strength > 0.95 && st.payload.last.length > 1, 'the late one plays in full: ' + JSON.stringify(st.payload.last));
  h.dispose();
});

test('round 5: an unshot bubble pops itself at the edge at power 1, with no score, no miss, the streak left alone', async () => {
  const s = stage('');
  s.cut.setPlan([{ type: 'bubble', kind: 'glitch', at: 1.38, popAt: 1.8, az: 8, el: 10 }]);
  const h = await mountIt(s);
  s.cut.score.combo = 6; s.cut.score.best = 6;
  let before = null, atPop = null;
  s.cut.on('pop', () => { atPop = { ...s.cut.score }; });
  await frames(s, h, 13, () => { if (!atPop) before = { ...s.cut.score }; });
  const pop = s.events.pop[0];
  assert.ok(pop, 'it popped');
  assert.deepEqual([pop.by, pop.power, pop.onBeat, pop.hand, pop.kind], ['edge', 1, false, null, 'glitch']);
  assert.ok(far(pop.point) < 1, 'at the edge');
  assert.ok(Math.abs(pop.t - (1.8 + PLAY.approachBeats * 0.6)) < 1 / 60 + 1e-9, 'on its way\'s last beat');
  assert.deepEqual([atPop.score, atPop.combo, atPop.pops], [before.score, before.combo, before.pops], 'the pop changed nothing');
  assert.deepEqual([s.cut.score.score, s.cut.score.pops, s.cut.score.misses], [0, 0, 0]);
  assert.equal(s.events.miss.length, 0, "no 'miss'");
  assert.equal(s.events.shot.length, 0);
  assert.equal(s.events.payload.length, 1);
  assert.deepEqual([s.events.payload[0].kind, s.events.payload[0].power], ['glitch', 1], 'its effect plays in full');
  assert.equal(h.api.stats().edgePops, 1);
  assert.equal(h.api.stats().liveBubbles, 0);
  h.dispose();
});

test('round 8: a flash bubble\'s cards always get about 1.2 s of flight, a far one\'s much more, a near one\'s thrown out and back', async () => {
  const s = stage('');
  const cards = [{ cutAt: 0, az: -15, el: -2 }, { cutAt: 0, az: 0, el: 1 }, { cutAt: 0, az: 15, el: -2 }];
  s.cut.setPlan([
    { type: 'bubble', kind: 'flash', at: 1.38, popAt: 1.8, az: -8, el: 10, cards },
    { type: 'bubble', kind: 'flash', at: 10.38, popAt: 10.8, az: 8, el: 10, cards },
  ]);
  const h = await mountIt(s);
  const flights = {}, shotAt = {}, most = {};
  let cardShot = null;
  await frames(s, h, 23, (t) => {   // pass 27: the flights are about 40 % longer
    const T = h.api.targets();
    for (const b of T.bubbles) {
      const early = Math.abs(b.popAt - 1.8) < 1e-6;
      if (!shotAt[b.id] && t >= (early ? b.popAt : b.edgeAt - 0.3)) { shotAt[b.id] = { early, power: b.power, near: b.near, dist: b.dist }; h.api.fireAt(b, 'right', { x: 0, y: 0, z: 0 }); }
    }
    for (const c of T.cards) {
      if (c.src !== 'flash') continue;
      const id = c.id.split('.')[0];
      (flights[id] || (flights[id] = new Map())).set(c.id, c.edgeAt - c.at);
      most[c.id] = Math.max(most[c.id] || 0, c.dist);
      // a card of the late bubble is shot at once, near as it is
      if (!cardShot && shotAt[id] && !shotAt[id].early) { cardShot = c.id; h.api.fireAt(c, 'left', { x: 0, y: 0, z: 0 }); }
    }
  });
  const ids = Object.keys(shotAt);
  assert.equal(ids.length, 2);
  const early = ids.find((i) => shotAt[i].early), late = ids.find((i) => !shotAt[i].early);
  const mean = (m) => [...m.values()].reduce((a, b) => a + b, 0) / m.size;
  assert.equal(flights[early].size, PLAY.flashCards); assert.equal(flights[late].size, PLAY.flashCards);
  assert.ok(shotAt[late].near > 0.9 && shotAt[late].dist < 1.2, 'the late one was near: ' + JSON.stringify(shotAt[late]));
  assert.ok(shotAt[early].dist > 4.2, 'the early one was far out: ' + shotAt[early].dist);
  for (const f of flights[late].values()) assert.ok(f >= 1.2 - 1e-9, 'a near one\'s cards still fly about 1.2 s: ' + f);
  for (const f of flights[early].values()) assert.ok(f >= 1.8 - 1e-9, 'a far one\'s much more: ' + f);
  assert.ok(mean(flights[late]) < mean(flights[early]), 'the nearer it was, the shorter: ' + mean(flights[late]).toFixed(2) + ' s against ' + mean(flights[early]).toFixed(2) + ' s');
  // thrown from near the player, the late one's cards went out toward the video before they came in
  const lateMost = Object.keys(most).filter((k) => k.startsWith(late + '.') && !s.events.cut.some((c) => c.id === k)).map((k) => most[k]);
  assert.ok(lateMost.length >= 2 && lateMost.every((d) => d > shotAt[late].dist + 1), 'out and back: ' + lateMost.map((d) => d.toFixed(2)).join(', '));
  // THE RULE: the three leave from the same point, and a card is shot the frame after it left
  assert.ok(cardShot && s.events.cut.some((c) => c.bubble === late), 'a card of the late one was shot the frame after it left: ' + JSON.stringify(s.events.cut.map((c) => c.id)));
  assert.deepEqual(s.events.pop.map((p) => p.power > 0.85), [false, true], 'power still rises with lateness');
  h.dispose();
});

test('round 8: an unshot flash bubble bursts its cards out at the edge, thrown out and back over at least 1.2 s, then they dissolve', async () => {
  const s = stage('');
  s.cut.setPlan([{ type: 'bubble', kind: 'flash', at: 1.38, popAt: 1.8, az: 0, el: 10, cards: [{ cutAt: 4, az: -15, el: -2 }, { cutAt: 4, az: 0, el: 1 }, { cutAt: 4, az: 15, el: -2 }] }]);
  const h = await mountIt(s);
  let thrown = null;
  const most = {};
  await frames(s, h, 14, () => {
    const T = h.api.targets().cards.filter((c) => c.src === 'flash');
    if (!thrown && T.length) thrown = T;
    for (const c of T) most[c.id] = Math.max(most[c.id] || 0, c.dist);
  });
  assert.equal(s.events.pop[0].by, 'edge');
  assert.ok(thrown && thrown.length === PLAY.flashCards, 'three cards burst out');
  for (const c of thrown) {
    assert.ok(far(c) < 1.2, 'from the edge: ' + far(c));
    assert.ok(c.edgeAt - c.at >= 1.2 - 1e-9, 'never too short to shoot: ' + (c.edgeAt - c.at));
    assert.ok(most[c.id] > 1.9, 'thrown out toward the video first: ' + most[c.id].toFixed(2));
  }
  assert.equal(s.events.miss.length, PLAY.flashCards, 'they dissolved as unshot cards do');
  assert.ok(s.events.miss.every((m) => m.kind === 'card' && far(m.point) < 1.2), 'back at the edge');
  assert.equal(s.cut.score.score, 0);
  assert.equal(s.events.payload.length, 0, 'a flash plays no dome effect: its cards are its effect');
  h.dispose();
});

test('round 8: a bubble starts at the video\'s face and holds the far half of its way for most of its flight', async () => {
  const s = stage('');
  s.cut.setPlan([
    { type: 'bubble', kind: 'spiral', at: 1.38, popAt: 1.8, az: 0, el: 10 },
    { type: 'bubble', kind: 'subliminal', at: 9.38, popAt: 9.8, az: -30, el: 20 },
  ]);
  const h = await mountIt(s);
  const seen = {};
  await frames(s, h, 20, () => {   // pass 27: the flights are about 40 % longer
    for (const b of h.api.targets().bubbles) (seen[b.id] || (seen[b.id] = [])).push({ t: s.cut.time(), d: b.dist, r: b.r, edgeAt: b.edgeAt, at: b.at });
  });
  const ids = Object.keys(seen);
  assert.equal(ids.length, 2);
  for (const id of ids) {
    const list = seen[id];
    const first = list[0], last = list[list.length - 1];
    assert.ok(first.d > 4.3 && first.d + first.r < 5, 'it starts at the 5 m picture\'s face, in front of it: ' + first.d.toFixed(3) + ' + ' + first.r.toFixed(3));
    const mid = (first.d + last.d) / 2;
    const farFrames = list.filter((q) => q.d > mid).length;
    assert.ok(farFrames / list.length >= 0.7, 'the far half holds most of its flight: ' + (farFrames / list.length).toFixed(2));
    assert.ok(last.d < 1, 'then it comes in to the edge: ' + last.d.toFixed(2));
    for (let i = 1; i < list.length; i++) assert.ok(list[i].d < list[i - 1].d + 1e-4, 'never going back out');
  }
  h.dispose();
});

test('round 8: recording over a level deals it, nobody shoots, every target pops itself on time, nothing is scored', async () => {
  const canvas = fakeCanvas();
  const s = stage('auto=1', { canvas });
  s.cut.setRecording(true);
  s.cut.setOverdub(true);
  const plan = [
    { type: 'bubble', kind: 'subliminal', at: 1.0, popAt: 1.42, az: -6, el: 6 },
    { type: 'card', at: 2.0, popAt: 2.42, az: 6, el: 6 },
    { type: 'bubble', kind: 'flash', at: 3.0, popAt: 3.42, az: 10, el: 12, cards: [{ cutAt: 6, az: -15, el: -2 }] },
    { type: 'bubble', kind: 'glitch', at: 4.0, popAt: 4.42, az: -12, el: 14 },
    { type: 'bubble', kind: 'spiral', at: 5.0, popAt: 5.42, az: 0, el: 10 },
  ];
  s.cut.setPlan(plan);
  const h = await mountIt(s);
  s.cut.score.combo = 4; s.cut.score.best = 4;
  const scoreBefore = { ...s.cut.score };
  const gone = {};
  await frames(s, h, 1.2);
  canvas.fire('pointermove', { clientX: 640, clientY: 300 });
  canvas.fire('pointerdown', { clientX: 640, clientY: 300, button: 0 });
  await frames(s, h, 9, (t) => {
    for (const b of h.api.targets().bubbles) gone[b.id] = t;
    for (const c of h.api.targets().cards) gone[c.id] = t;
  });
  const st = h.api.stats();
  assert.equal(st.overdub.on, true);
  assert.equal(s.events.spawn.length, plan.length, 'the level is dealt as in play');
  assert.equal(st.overdub.pops, 4); assert.equal(st.overdub.breaks, 1);
  // every bubble popped itself on its kick, softly, by itself
  const pops = s.events.pop;
  assert.equal(pops.length, 4);
  for (const p of pops) {
    const e = plan.find((q) => q.type === 'bubble' && q.kind === p.kind);
    assert.ok(p.now >= e.popAt && p.now < e.popAt + 1 / 60 + 1e-9, p.kind + ' on its kick: ' + p.now);
    assert.deepEqual([p.by, p.power, p.onBeat, p.hand], ['overdub', 0, false, null]);
  }
  // the card broke on its kick (it was last seen in the air the frame before)
  const card = s.events.spawn.find((e) => e.type === 'card');
  assert.ok(Math.abs(gone[card.id] - 2.42) < 2 / 60, 'the card broke on its kick: ' + gone[card.id]);
  assert.equal(s.events.shot.length, 0, 'no shot, not even the ghost\'s or the click\'s');
  assert.equal(s.events.cut.length + s.events.miss.length + s.events.payload.length, 0, 'no cut, no miss, no effect over the video');
  assert.equal(st.flashCards, 0, 'a flash bubble throws no cards over his take');
  assert.deepEqual({ ...s.cut.score }, scoreBefore, 'nothing scored, the streak untouched');
  assert.equal(s.events.score, 0, "no 'score'");
  assert.equal(s.cut.live.aim[2].on, true, 'the pointer\'s aim is still written for his taps');
  assert.equal(st.liveBubbles + st.liveCards, 0);
  h.dispose();
  const c = s.counts();
  assert.ok(c.released >= c.picked - 1, 'every picture lent is given back');
});

test('round 5: nothing is dealt while recording: no target, no shot, the aims still written', async () => {
  const canvas = fakeCanvas();
  const s = stage('auto=1', { canvas });
  s.cut.setRecording(true);
  s.cut.setPlan([
    { type: 'bubble', kind: 'subliminal', at: 1.0, popAt: 1.42, az: -6, el: 6 },
    { type: 'card', at: 2.0, popAt: 2.42, az: 6, el: 6 },
  ]);
  const h = await mountIt(s);
  await frames(s, h, 1.2);
  canvas.fire('pointermove', { clientX: 640, clientY: 300 });
  canvas.fire('pointerdown', { clientX: 640, clientY: 300, button: 0 });
  await frames(s, h, 6);
  const st = h.api.stats();
  assert.equal(st.recording, true);
  assert.ok(st.recFrames > 300);
  assert.equal(s.events.spawn.length, 0, 'nothing dealt');
  assert.equal(s.events.shot.length + s.events.pop.length + s.events.cut.length + s.events.payload.length, 0, 'no shot');
  assert.equal(st.spawned, 0);
  assert.equal(s.cut.live.bubbles.n + s.cut.live.cards.n, 0, 'nothing in the air');
  assert.equal(s.cut.live.aim[2].on, true, 'the pointer\'s aim is still written');
  assert.equal(s.cut.score.score, 0);
  h.dispose();
});

test('round 5: a hand-made entry\'s aim places its target on that line, held inside the seated window', async () => {
  const s = stage('');
  s.cut.setPlan([
    { type: 'bubble', kind: 'spiral', at: 1.0, popAt: 1.42, az: 0, el: 0, aim: { az: -25, el: 18 } },
    { type: 'card', at: 2.0, popAt: 2.42, aim: { az: 80, el: -40 } },
  ]);
  const h = await mountIt(s);
  await frames(s, h, 2.5);
  const [b, c] = s.events.spawn.map((e) => angOf(e.point));
  assert.ok(Math.abs(b.az + 25) < 0.5 && Math.abs(b.el - 18) < 0.5, 'the bubble on its line: ' + JSON.stringify(b));
  assert.ok(Math.abs(c.az - PLAY.spawnAzDeg) < 0.5 && Math.abs(c.el - PLAY.spawnElDeg[0]) < 0.5, 'the card held in the window: ' + JSON.stringify(c));
  assert.equal(h.api.stats().aimed, 2);
  h.dispose();
});
