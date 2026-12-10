// node --test dome/cut/tests/play-payload.test.mjs   lane SHOOT (round 4): what a shot bubble sets off. Each of the
// three effect bubbles (subliminal, spiral, glitch) plays its own kind through the dome's own effects family; the
// spiral and the glitch are cut short on this file's clock; two effects keep the least gap, a bubble shot inside it
// plays a moment later and a third inside it is merged; a kind that cannot play falls back to a word; in node with no
// DOM the spacing and its events go on. (A stand-in family here, no browser.)
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { createCut, PLAY } from '../core/contract.js';
import { createPayload, spacing, KINDS, DOME_KIND, PAYLOAD } from '../play/payload.js';

/** A stand-in for the dome's effects family: it records what it was asked, through the handles payload.js uses. */
function fakeEffects(log) {
  return () => {
    let spiralLive = false;
    return {
      mount() { log.push(['mount']); }, unmount() { log.push(['unmount']); },
      tick() {}, setWords(w, n) { log.push(['words', n]); }, setVeil() {}, setPalette() {},
      fire(k) { log.push(['fire', k]); if (k === 'spiral') spiralLive = true; return k; },
      sub: { showWord(w) { log.push(['word', w]); return true; } },
      near: { live: () => spiralLive, end() { spiralLive = false; log.push(['spiralEnd']); } },
      source: { send(type, d) { log.push([type, d && d.kind]); } },
      stats: () => ({ fired: {}, refused: {}, words: {} }),
    };
  };
}
const xrStub = () => ({ rig: { visible: false }, head: {}, on: () => () => {} });
const media = { counts: () => ({ items: 10, stills: 10, gifs: 0, videos: 0 }), items: [1] };
/** A cut whose clock the test sets. */
function clocked() { const cut = createCut(); let now = 0; cut.setClock(() => now); return { cut, at: (t) => { now = t; } }; }

test('the three effect kinds, and only they, each played as the dome plays it', () => {
  assert.deepEqual(KINDS.slice().sort(), ['glitch', 'spiral', 'subliminal']);
  assert.deepEqual(DOME_KIND, { subliminal: 'subword', spiral: 'spiral', glitch: 'glitch' });
});

test('the spacing: at once after the gap, a moment later inside it, merged when one already waits, at once after a seek back', () => {
  assert.deepEqual(spacing(10, 5, null), { play: 'now', at: 10 });
  assert.deepEqual(spacing(6, 5, null), { play: 'later', at: 5 + PAYLOAD.minGapS });
  assert.equal(spacing(6.5, 5, 7.4).play, 'merge');
  assert.equal(spacing(2, 5, null).play, 'now');
});

test('each shot bubble plays its own kind through the dome\'s family and emits payload; the spiral and the glitch are cut short', async () => {
  const { cut, at } = clocked();
  const log = [], events = [];
  cut.on('payload', (e) => events.push(e));
  const p = createPayload({ xr: xrStub(), cut, media, factory: fakeEffects(log) });
  await p.ready;
  assert.ok(log.some((l) => l[0] === 'mount'), 'the family was mounted');
  let t = 10;
  for (const kind of ['subliminal', 'spiral', 'glitch', 'spiral']) {
    at(t);
    assert.equal(p.fire({ id: 'b' + t, kind, point: { x: 0, y: 1, z: -4 }, t }), 'now');
    for (let f = 0; f < 80; f++) p.frame(0.05, true);
    t += PAYLOAD.minGapS + 0.1;
  }
  assert.deepEqual(events.map((e) => e.kind), ['subliminal', 'spiral', 'glitch', 'spiral']);
  for (const e of events) assert.ok(e.point && e.id);
  const fired = log.filter((l) => l[0] === 'fire').map((l) => l[1]);
  assert.deepEqual(fired, ['subword', 'spiral', 'glitch', 'spiral']);
  assert.ok(log.some((l) => l[0] === 'spiralEnd'), 'the spiral was ended early');
  assert.ok(log.some((l) => l[0] === 'holdEnd' && l[1] === 'braindrain'), 'the glitch was ended early');
  assert.equal(p.stats().dealt, 4);
  p.dispose();
  assert.ok(log.some((l) => l[0] === 'unmount'));
});

test('two bubbles shot close together: the second plays when the gap is over, a third inside it is merged', async () => {
  const { cut, at } = clocked();
  const log = [], events = [];
  cut.on('payload', (e) => events.push(e));
  const p = createPayload({ xr: xrStub(), cut, media, factory: fakeEffects(log) });
  await p.ready;
  at(5);
  assert.equal(p.fire({ id: 'a', kind: 'spiral', t: 5 }), 'now');
  assert.equal(p.fire({ id: 'b', kind: 'glitch', t: 5.5 }), 'later');
  assert.equal(p.fire({ id: 'c', kind: 'subliminal', t: 5.7 }), 'merge');
  assert.equal(events.length, 1);
  at(5 + PAYLOAD.minGapS - 0.05); p.frame(0.05, true);
  assert.equal(events.length, 1, 'not before the gap is over');
  at(5 + PAYLOAD.minGapS + 0.01); p.frame(0.05, true);
  assert.deepEqual(events.map((e) => e.kind), ['spiral', 'glitch']);
  assert.equal(p.stats().merged, 1);
  p.dispose();
});

test('a kind that cannot play falls back to a word; in node with no DOM the events go on', async () => {
  const { cut } = clocked();
  const log = [];
  const empty = { counts: () => ({ items: 0, stills: 0, gifs: 0, videos: 0 }), items: [] };
  const p = createPayload({ xr: xrStub(), cut, media: empty, factory: fakeEffects(log) });
  await p.ready;
  p.fire({ id: 'g', kind: 'glitch', t: 1 });
  assert.deepEqual(log.filter((l) => l[0] === 'fire').map((l) => l[1]), ['subword'], 'no picture for the glitch: a word');
  assert.equal(p.stats().swapped, 1);
  assert.equal(p.fire({ id: 'x', kind: 'flash', t: 9 }), null, 'a flash is not an effect here (its cards are)');
  p.dispose();
  const events = [];
  cut.on('payload', (e) => events.push(e));
  const bare = createPayload({ xr: xrStub(), cut, media });
  await bare.ready;
  assert.equal(bare.effects, null);
  assert.equal(bare.fire({ id: 'n', kind: 'spiral', t: 100 }), 'now');
  assert.equal(events.length, 1);
  bare.dispose();
});

// ---------------------------------------------------------------- round 5: power
/**
 * A stand-in family that draws like the dome's does: every tick writes the spiral's three layers, the glitch's picture
 * shell and the subliminal word fresh (a subliminal shows for `frames` frames once armed), so the test can read what
 * payload.js left of them after its own scaling.
 */
function drawingEffects(log, frames = 9) {
  return () => {
    let spiral = false, glitch = false;
    const sub = { armed: false, left: 0, shown: 0, material: { opacity: 0 }, mesh: { visible: false } };
    const u = (v) => ({ value: v });
    const near = { material: { opacity: 0, uniforms: { uOpacity: u(0) } }, inner: { material: { opacity: 0, uniforms: { uOpacity: u(0) } } },
      motes: { material: { uniforms: { uAlpha: u(0) } } }, live: () => spiral, end() { spiral = false; log.push(['spiralEnd']); } };
    const drain = { uniforms: { uOpacity: u(0) }, setOpacity(v) { this.uniforms.uOpacity.value = v; } };
    return {
      mount() {}, unmount() {}, setWords() {}, setVeil() {}, setPalette() {},
      fire(k) {
        log.push(['fire', k]);
        if (k === 'spiral') spiral = true;
        if (k === 'glitch') glitch = true;
        if (k === 'subword') { sub.armed = true; sub.left = frames; sub.started = false; }
        return k;
      },
      tick() {
        near.material.opacity = spiral ? 0.8 : 0; near.material.uniforms.uOpacity.value = near.material.opacity;
        near.inner.material.opacity = spiral ? 0.5 : 0; near.inner.material.uniforms.uOpacity.value = near.inner.material.opacity;
        near.motes.material.uniforms.uAlpha.value = spiral ? 0.4 : 0;
        drain.setOpacity(glitch ? 0.9 : 0);
        if (!sub.armed) { sub.material.opacity = 0; sub.mesh.visible = false; return; }
        if (!sub.started) { sub.started = true; sub.shown++; }
        if (sub.left > 0) { sub.left--; sub.material.opacity = 1; sub.mesh.visible = true; } else { sub.armed = false; sub.material.opacity = 0; sub.mesh.visible = false; }
      },
      near,
      presenter: { world: { shells: { braindrain: drain }, discs: {} } },
      sub: { material: sub.material, mesh: sub.mesh, showWord() { sub.armed = true; sub.left = frames; sub.started = false; return true; },
        stats: () => ({ shown: sub.shown, armed: sub.armed, mode: String(frames) }) },
      source: { send(type, d) { log.push([type, d && d.kind]); if (d && d.kind === 'braindrain' && type === 'holdEnd') glitch = false; } },
      stats: () => ({ fired: {}, refused: {}, words: {} }),
    };
  };
}

test('round 5: power scales each effect: light and brief at the floor, today\'s strength and a little longer at the edge', async () => {
  const runs = {};
  for (const power of [0, 1]) {
    const { cut, at } = clocked();
    const log = [], events = [];
    cut.on('payload', (e) => events.push(e));
    const p = createPayload({ xr: xrStub(), cut, media, factory: drawingEffects(log) });
    await p.ready;
    const fx = p.effects;
    const r = { power, events };
    // the spiral: its strength in each layer, and how long until it was ended
    at(10); p.fire({ id: 's', kind: 'spiral', t: 10, power });
    p.frame(0.02, true);
    r.spiral = [fx.near.material.opacity, fx.near.material.uniforms.uOpacity.value, fx.near.inner.material.opacity, fx.near.motes.material.uniforms.uAlpha.value];
    let ms = 20;
    while (!log.some((l) => l[0] === 'spiralEnd') && ms < 10000) { p.frame(0.02, true); ms += 20; }
    r.spiralMs = ms;
    // the glitch: its picture shell's strength, and how long until it was ended
    at(20); p.fire({ id: 'g', kind: 'glitch', t: 20, power });
    p.frame(0.02, true);
    r.glitch = fx.presenter.world.shells.braindrain.uniforms.uOpacity.value;
    ms = 20;
    while (!log.some((l) => l[0] === 'holdEnd' && l[1] === 'braindrain') && ms < 10000) { p.frame(0.02, true); ms += 20; }
    r.glitchMs = ms;
    // the subliminal: how many frames its word showed, and how strong
    at(30); p.fire({ id: 'w', kind: 'subliminal', t: 30, power });
    r.subFrames = 0; r.subOpacity = 0;
    for (let f = 0; f < 20; f++) { p.frame(0.011, true); if (fx.sub.material.opacity > 0) { r.subFrames++; r.subOpacity = Math.max(r.subOpacity, fx.sub.material.opacity); } }
    r.stats = p.stats();
    runs[power] = r;
    p.dispose();
  }
  const lo = runs[0], hi = runs[1];
  assert.deepEqual(lo.events.map((e) => e.power), [0, 0, 0], "'payload' carries the power");
  assert.deepEqual(hi.events.map((e) => e.power), [1, 1, 1]);
  const near = (a, b) => Math.abs(a - b) < 1e-6;
  assert.ok(near(hi.spiral[0], 0.8) && near(hi.spiral[2], 0.5) && near(hi.spiral[3], 0.4), 'at the edge the spiral is today\'s: ' + hi.spiral);
  assert.ok(lo.spiral.every((v, i) => near(v, hi.spiral[i] * PLAY.powerFloor)), 'at the floor every layer of it is a light touch: ' + lo.spiral);
  assert.ok(near(hi.glitch, 0.9) && near(lo.glitch, 0.9 * PLAY.powerFloor), 'the glitch picture: ' + lo.glitch + ' and ' + hi.glitch);
  const full = PAYLOAD.spiralS * 1000;
  assert.ok(hi.spiralMs >= full && hi.spiralMs <= full * 1.3, 'at the edge today\'s spiral or a little longer: ' + hi.spiralMs);
  assert.ok(Math.abs(lo.spiralMs / hi.spiralMs - PLAY.powerFloor) < 0.05, 'at the floor a brief one: ' + lo.spiralMs + ' ms');
  assert.ok(Math.abs(lo.glitchMs / hi.glitchMs - PLAY.powerFloor) < 0.05 && hi.glitchMs >= PAYLOAD.washS * 1000, 'the glitch: ' + lo.glitchMs + ' and ' + hi.glitchMs);
  assert.equal(hi.subFrames, 9, 'at the edge the word shows every frame the dome shows it');
  assert.ok(near(hi.subOpacity, 1));
  assert.ok(lo.subFrames >= 1 && lo.subFrames <= 3, 'at the floor a few frames: ' + lo.subFrames);
  assert.ok(near(lo.subOpacity, PLAY.powerFloor), 'and light: ' + lo.subOpacity);
  assert.equal(lo.stats.last.strength, PLAY.powerFloor);
  assert.ok(hi.stats.last.strength === 1 && hi.stats.last.length > 1);
});
